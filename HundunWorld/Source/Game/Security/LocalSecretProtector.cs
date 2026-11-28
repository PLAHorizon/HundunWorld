using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace Game.Security
{
    /// <summary>
    /// 本地敏感字段（登录密码等）的保护器。
    ///
    /// <para>
    /// 为什么不直接做「单向哈希」：本作登录走 OAuth password grant，客户端每次登录都要把
    /// <b>真实密码</b>提交给服务端；只存哈希则无法再自动回填、也就无法自动登录，功能会废掉。
    /// 所以这里用的是「随机盐 + PBKDF2 派生密钥 + AES-GCM 认证加密」的可逆方案：
    /// </para>
    /// <list type="bullet">
    /// <item>磁盘上不再有明文，也没有可一眼看穿的 Base64；</item>
    /// <item>每条记录独立随机盐，同一密码两次加密结果不同；</item>
    /// <item>密钥掺入本机机器名/用户名，把存档拷到别的机器上解不开（会退化为「请重新输入密码」）；</item>
    /// <item>AES-GCM 带认证标签，密文被篡改会解密失败而不是解出垃圾。</item>
    /// </list>
    ///
    /// <para>
    /// 明确的能力边界：这挡不住「在本机逆向客户端并拿到派生逻辑」的攻击者
    /// （纯客户端加密在理论上都做不到）。要再强一档需要接 Windows DPAPI 或把密码换成
    /// 服务端签发的长期令牌，那是另一套改造。当前目标是：存档/配置文件被翻看、
    /// 被复制、被云同步时不再泄露密码。
    /// </para>
    /// </summary>
    public static class LocalSecretProtector
    {
        /// <summary>密文前缀，用于区分历史遗留的 Base64 明文。</summary>
        private const string Prefix = "pwd:v1:";

        private const int SaltSize = 16;
        private const int NonceSize = 12;
        private const int TagSize = 16;
        private const int KeySize = 32;
        private const int Iterations = 120_000;

        /// <summary>掩码占位符，表示「有账号但不记住密码」，原样透传。</summary>
        private const string MaskedPlaceholder = "*********";

        /// <summary>
        /// 派生密钥时掺入的本机熵。刻意不做持久化：换机器/换用户就解不开，这正是我们要的。
        /// </summary>
        private static readonly string MachineEntropy =
            "HundunWorld|LocalSecret|v1|" + Environment.MachineName + "|" + Environment.UserName;

        // 同一条记录在一次运行里会被反复加解密（预填、登录、保存），缓存派生结果避免反复跑 PBKDF2。
        private static readonly Dictionary<string, byte[]> KeyCache = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        private static readonly object KeyCacheLock = new object();
        private const int KeyCacheLimit = 8;

        /// <summary>
        /// 加密明文。空串原样返回（不发散出「空密文」）。
        /// </summary>
        public static string Protect(string plainText)
        {
            if (string.IsNullOrEmpty(plainText))
                return string.Empty;

            // 已经是密文就不要重复加密
            if (IsProtected(plainText))
                return plainText;

            // 掩码占位符不是秘密，原样保留语义（表示「有账号但不记住密码」）
            if (plainText == MaskedPlaceholder)
                return plainText;

            byte[] salt = RandomNumberGenerator.GetBytes(SaltSize);
            byte[] nonce = RandomNumberGenerator.GetBytes(NonceSize);
            byte[] key = DeriveKey(salt, insertIntoCache: true);

            byte[] plain = Encoding.UTF8.GetBytes(plainText);
            byte[] cipher = new byte[plain.Length];
            byte[] tag = new byte[TagSize];

            using (var aes = new AesGcm(key, TagSize))
            {
                aes.Encrypt(nonce, plain, cipher, tag);
            }

            byte[] payload = new byte[SaltSize + NonceSize + TagSize + cipher.Length];
            Buffer.BlockCopy(salt, 0, payload, 0, SaltSize);
            Buffer.BlockCopy(nonce, 0, payload, SaltSize, NonceSize);
            Buffer.BlockCopy(tag, 0, payload, SaltSize + NonceSize, TagSize);
            Buffer.BlockCopy(cipher, 0, payload, SaltSize + NonceSize + TagSize, cipher.Length);

            return Prefix + Convert.ToBase64String(payload);
        }

        /// <summary>
        /// 解密。失败（换机器、密文损坏、旧格式异常）统一返回 <see cref="string.Empty"/>，
        /// 让调用方退化为「请重新输入密码」，而不是把乱码填进输入框。
        /// <para>
        /// 对非本格式的值<b>原样返回</b>：历史存档里 Passports 集合的密码是明文，
        /// 不能拿 Base64 去解（形如 "abcd1234" 的明文会被解成乱码）。
        /// 旧 Base64 字段请用 <see cref="UnprotectLegacyBase64"/>。
        /// </para>
        /// </summary>
        public static string Unprotect(string storedValue)
        {
            if (string.IsNullOrEmpty(storedValue))
                return string.Empty;

            if (!IsProtected(storedValue))
                return storedValue;

            return Decrypt(storedValue);
        }

        /// <summary>
        /// 解密「历史上以 Base64 存储」的字段（如 GameConfig 的 SavedPassword）。
        /// 非本格式时按旧 Base64 解码，从而兼容老存档，并在下次保存时自动升级为密文。
        /// </summary>
        public static string UnprotectLegacyBase64(string storedValue)
        {
            if (string.IsNullOrEmpty(storedValue))
                return string.Empty;

            // 历史掩码占位符原样返回，保持「已记住账号但不记密码」的语义
            if (storedValue == MaskedPlaceholder)
                return MaskedPlaceholder;

            if (!IsProtected(storedValue))
                return LegacyBase64Decode(storedValue);

            return Decrypt(storedValue);
        }

        private static string Decrypt(string storedValue)
        {
            try
            {
                byte[] payload = Convert.FromBase64String(storedValue.Substring(Prefix.Length));
                if (payload.Length < SaltSize + NonceSize + TagSize)
                    return string.Empty;

                byte[] salt = new byte[SaltSize];
                byte[] nonce = new byte[NonceSize];
                byte[] tag = new byte[TagSize];
                int cipherLength = payload.Length - SaltSize - NonceSize - TagSize;
                byte[] cipher = new byte[cipherLength];

                Buffer.BlockCopy(payload, 0, salt, 0, SaltSize);
                Buffer.BlockCopy(payload, SaltSize, nonce, 0, NonceSize);
                Buffer.BlockCopy(payload, SaltSize + NonceSize, tag, 0, TagSize);
                Buffer.BlockCopy(payload, SaltSize + NonceSize + TagSize, cipher, 0, cipherLength);

                byte[] key = DeriveKey(salt, insertIntoCache: true);
                byte[] plain = new byte[cipherLength];

                using (var aes = new AesGcm(key, TagSize))
                {
                    aes.Decrypt(nonce, cipher, tag, plain);
                }

                return Encoding.UTF8.GetString(plain);
            }
            catch
            {
                return string.Empty;
            }
        }

        /// <summary>判断某个存储值是否已是本格式密文。</summary>
        public static bool IsProtected(string value)
        {
            return !string.IsNullOrEmpty(value) && value.StartsWith(Prefix, StringComparison.Ordinal);
        }

        private static byte[] DeriveKey(byte[] salt, bool insertIntoCache)
        {
            string cacheKey = Convert.ToBase64String(salt);
            lock (KeyCacheLock)
            {
                if (KeyCache.TryGetValue(cacheKey, out var cached) && cached != null)
                    return cached;
            }

            byte[] key;
            using (var kdf = new Rfc2898DeriveBytes(MachineEntropy, salt, Iterations, HashAlgorithmName.SHA256))
            {
                key = kdf.GetBytes(KeySize);
            }

            if (insertIntoCache)
            {
                lock (KeyCacheLock)
                {
                    if (KeyCache.Count >= KeyCacheLimit)
                        KeyCache.Clear();
                    KeyCache[cacheKey] = key;
                }
            }

            return key;
        }

        private static string LegacyBase64Decode(string value)
        {
            try
            {
                return Encoding.UTF8.GetString(Convert.FromBase64String(value));
            }
            catch
            {
                // 连 Base64 都不是，当作明文原样返回，避免把用户既有存档读废
                return value;
            }
        }
    }
}
