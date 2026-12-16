using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MetaHuman
{
    /// <summary>
    /// 创角「捏脸码」：把一份外观差量压成一段可复制、可分享的短文本。
    /// <para>
    /// 对齐燕云十六声的「导入捏脸 / 捏脸码」：玩家把码发给别人，对方在同模板的会话里导入即可得到同一张脸。
    /// 只依赖模板下标与 16 位量化，不写盘、不联网；解码失败必须点名原因（模板不同代/校验和不符/文本非法），
    /// 不能静默返回一张中性脸。
    /// </para>
    /// <para>
    /// 二进制布局（大端/小端按 BinaryWriter 的默认小端）：
    /// Magic(4) | 版本(1) | 标志(1) | 模板 Id(ushort 长度 + UTF-8) | 模板参数数(ushort) |
    /// 条目数(ushort) | [参数下标(ushort) + 量化值(ushort)]... | 校验和(uint，覆盖前面全部字节)。
    /// 整段做 Base64Url 编码并加 <see cref="Prefix"/> 前缀，便于玩家辨认与聊天工具转发。
    /// </para>
    /// </summary>
    public static class MetaHumanFaceCode
    {
        /// <summary>捏脸码前缀；导入时大小写不敏感，前缀后可带换行/空格。</summary>
        public const string Prefix = "MHF1-";

        private const uint Magic = 0x3146484Du; // 'M','H','F','1'（小端读出的常量）
        private const byte FormatVersion = 1;
        private const byte FlagLinkSymmetric = 1;
        private const int MaxEntries = 4096;

        /// <summary>
        /// 导出捏脸码。模板或快照为空、条目超限时返回 null（调用方据此报「导出失败」，不发明一张脸）。
        /// 快照里查不到当前模板的参数会被跳过：分享码只带当前模板认得的项。
        /// </summary>
        public static string Encode(MetaHumanLook look, MetaHumanTemplate template)
        {
            if (look == null || template == null)
            {
                return null;
            }

            template.EnsureIndexed();

            // 按下标编码，但**不能读 MetaHumanParameter.Index**：那个字段是模板装配时写的可变状态，
            // 同进程里做一次 Merge 就会把共享参数对象的 Index 改成合并后的位置（实测脸模板变成 605+），
            // 于是同一份脸编出的码指向的是别的模板槽位。这里按当前模板自己的 Parameters 顺序编号。
            Dictionary<string, int> positions = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < template.Parameters.Count; i++)
            {
                MetaHumanParameter p = template.Parameters[i];
                if (p != null && !string.IsNullOrEmpty(p.Id))
                {
                    positions[p.Id] = i;
                }
            }

            List<KeyValuePair<int, ushort>> entries = new List<KeyValuePair<int, ushort>>();
            if (look.Values != null)
            {
                foreach (KeyValuePair<string, float> kv in look.Values)
                {
                    int index;
                    MetaHumanParameter p = template.Find(kv.Key);
                    if (p == null || !positions.TryGetValue(kv.Key, out index))
                    {
                        continue;
                    }

                    entries.Add(new KeyValuePair<int, ushort>(index, Quantize(p, kv.Value)));
                }
            }

            if (entries.Count > MaxEntries)
            {
                return null;
            }

            // 按模板下标排序：同一份脸无论字典遍历顺序如何，产出的码逐字节一致（可做分享去重）。
            entries.Sort(delegate (KeyValuePair<int, ushort> a, KeyValuePair<int, ushort> b)
            {
                return a.Key.CompareTo(b.Key);
            });

            byte[] payload;
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8))
            {
                w.Write(Magic);
                w.Write(FormatVersion);
                w.Write(look.LinkSymmetric ? FlagLinkSymmetric : (byte)0);
                WriteString(w, template.TemplateId);
                w.Write((ushort)Math.Min(template.Parameters.Count, ushort.MaxValue));
                w.Write((ushort)entries.Count);
                for (int i = 0; i < entries.Count; i++)
                {
                    w.Write((ushort)entries[i].Key);
                    w.Write(entries[i].Value);
                }

                w.Flush();
                payload = ms.ToArray();
            }

            byte[] full = new byte[payload.Length + 4];
            Buffer.BlockCopy(payload, 0, full, 0, payload.Length);
            uint checksum = Fnv1a(payload, 0, payload.Length);
            full[payload.Length] = (byte)(checksum & 0xFFu);
            full[payload.Length + 1] = (byte)((checksum >> 8) & 0xFFu);
            full[payload.Length + 2] = (byte)((checksum >> 16) & 0xFFu);
            full[payload.Length + 3] = (byte)((checksum >> 24) & 0xFFu);

            return Prefix + ToBase64Url(full);
        }

        /// <summary>
        /// 解析捏脸码。成功时 <paramref name="look"/> 已按当前模板校验（键存在、值在区间内、校验和自证），
        /// 可直接交给 <see cref="MetaHumanSession.ApplyLook"/>。
        /// </summary>
        public static bool TryDecode(string code, MetaHumanTemplate template, out MetaHumanLook look, out string error)
        {
            look = null;
            error = null;

            if (string.IsNullOrEmpty(code))
            {
                error = "捏脸码为空";
                return false;
            }

            if (template == null)
            {
                error = "没有可用的模板，捏脸码无法校验";
                return false;
            }

            template.EnsureIndexed();

            string text = StripWhitespace(code.Trim());
            if (text.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
            {
                text = text.Substring(Prefix.Length);
            }

            if (text.Length == 0)
            {
                error = "捏脸码只有前缀，没有内容";
                return false;
            }

            byte[] data;
            try
            {
                data = FromBase64Url(text);
            }
            catch (FormatException)
            {
                error = "捏脸码不是合法文本（Base64 解析失败）";
                return false;
            }

            if (data.Length < 4 + 1 + 1 + 2 + 2 + 2 + 4)
            {
                error = "捏脸码长度不足（可能被截断）";
                return false;
            }

            uint actual = Fnv1a(data, 0, data.Length - 4);
            uint expected = (uint)(data[data.Length - 4]
                                   | (data[data.Length - 3] << 8)
                                   | (data[data.Length - 2] << 16)
                                   | (data[data.Length - 1] << 24));
            if (actual != expected)
            {
                error = "捏脸码校验和不符（可能被截断或改过）";
                return false;
            }

            try
            {
                using (MemoryStream ms = new MemoryStream(data, 0, data.Length - 4))
                using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
                {
                    uint magic = r.ReadUInt32();
                    if (magic != Magic)
                    {
                        error = "捏脸码魔数不匹配，不是本游戏的捏脸码";
                        return false;
                    }

                    byte version = r.ReadByte();
                    if (version != FormatVersion)
                    {
                        error = "捏脸码版本 " + version + " 不被支持（当前 " + FormatVersion + "）";
                        return false;
                    }

                    byte flags = r.ReadByte();
                    string templateId = ReadString(r);
                    int templateParamCount = r.ReadUInt16();
                    int entryCount = r.ReadUInt16();

                    if (entryCount > MaxEntries)
                    {
                        error = "捏脸码条目数非法：" + entryCount;
                        return false;
                    }

                    if (templateParamCount != template.Parameters.Count)
                    {
                        error = "捏脸码按 " + templateParamCount + " 个参数导出，当前模板是 "
                                + template.Parameters.Count + " 个（槽位可能已漂移）";
                        return false;
                    }

                    if (!string.Equals(templateId, template.TemplateId, StringComparison.Ordinal))
                    {
                        error = "捏脸码属于模板 " + templateId + "，当前是 " + template.TemplateId;
                        return false;
                    }

                    MetaHumanLook result = new MetaHumanLook();
                    result.TemplateId = template.TemplateId;
                    result.TemplateVersion = template.Version != null ? template.Version.ToString() : "0";
                    result.TemplateParamCount = template.Parameters.Count;
                    result.LinkSymmetric = (flags & FlagLinkSymmetric) != 0;

                    for (int i = 0; i < entryCount; i++)
                    {
                        int index = r.ReadUInt16();
                        int quantized = r.ReadUInt16();
                        if (index < 0 || index >= template.Parameters.Count)
                        {
                            error = "捏脸码引用了不存在的参数下标 " + index;
                            return false;
                        }

                        MetaHumanParameter p = template.Parameters[index];
                        if (p == null || string.IsNullOrEmpty(p.Id))
                        {
                            error = "捏脸码下标 " + index + " 在模板里没有对应参数";
                            return false;
                        }

                        if (result.Values.ContainsKey(p.Id))
                        {
                            error = "捏脸码里参数 " + p.Id + " 出现多次";
                            return false;
                        }

                        result.Values[p.Id] = Dequantize(p, quantized);
                    }

                    result.Checksum = MetaHumanLook.ComputeChecksum(result.Values);
                    List<string> problems = result.ValidateAgainst(template);
                    if (problems.Count > 0)
                    {
                        error = "捏脸码与当前模板不兼容：" + string.Join(" | ", problems.ToArray());
                        return false;
                    }

                    look = result;
                    return true;
                }
            }
            catch (EndOfStreamException)
            {
                error = "捏脸码在读取中提前结束（数据不完整）";
                return false;
            }
            catch (IOException)
            {
                error = "捏脸码读取失败（数据不完整）";
                return false;
            }
        }

        private static ushort Quantize(MetaHumanParameter p, float value)
        {
            float span = p.Max - p.Min;
            if (span <= 1e-9f || float.IsNaN(span))
            {
                return 0;
            }

            float t = (p.Clamp(value) - p.Min) / span;
            int q = (int)Math.Round(t * 65535f, MidpointRounding.AwayFromZero);
            if (q < 0)
            {
                q = 0;
            }
            else if (q > 65535)
            {
                q = 65535;
            }

            return (ushort)q;
        }

        private static float Dequantize(MetaHumanParameter p, int quantized)
        {
            if (p.Max - p.Min <= 1e-9f)
            {
                return p.Min;
            }

            float value = p.Min + (p.Max - p.Min) * (quantized / 65535f);
            // 反量化可能因浮点舍入落到区间外一点点（ValidateAgainst 是严格比较），这里先钳回去。
            return p.Clamp(value);
        }

        private static void WriteString(BinaryWriter w, string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                w.Write((ushort)0);
                return;
            }

            byte[] bytes = Encoding.UTF8.GetBytes(value);
            if (bytes.Length > ushort.MaxValue)
            {
                throw new InvalidDataException("字符串过长：" + value);
            }

            w.Write((ushort)bytes.Length);
            w.Write(bytes);
        }

        private static string ReadString(BinaryReader r)
        {
            ushort length = r.ReadUInt16();
            if (length == 0)
            {
                return string.Empty;
            }

            byte[] bytes = r.ReadBytes(length);
            if (bytes.Length != length)
            {
                throw new EndOfStreamException("字符串长度声明 " + length + "，实读 " + bytes.Length);
            }

            return Encoding.UTF8.GetString(bytes);
        }

        private static string StripWhitespace(string text)
        {
            StringBuilder sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                if (!char.IsWhiteSpace(text[i]))
                {
                    sb.Append(text[i]);
                }
            }

            return sb.ToString();
        }

        private static string ToBase64Url(byte[] data)
        {
            return Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private static byte[] FromBase64Url(string text)
        {
            string s = text.Replace('-', '+').Replace('_', '/');
            switch (s.Length % 4)
            {
                case 2:
                    s += "==";
                    break;
                case 3:
                    s += "=";
                    break;
            }

            return Convert.FromBase64String(s);
        }

        /// <summary>FNV-1a 32：与外观快照的校验和同族，跨端可复算。</summary>
        private static uint Fnv1a(byte[] bytes, int offset, int length)
        {
            const uint offsetBasis = 2166136261u;
            const uint prime = 16777619u;
            uint hash = offsetBasis;
            for (int i = 0; i < length; i++)
            {
                hash = (hash ^ bytes[offset + i]) * prime;
            }

            return hash;
        }
    }
}
