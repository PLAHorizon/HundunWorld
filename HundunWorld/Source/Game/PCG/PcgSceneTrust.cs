namespace HundunWorld.Game.PCG
{
    /// <summary>
    /// 客户端验签信任锚：服务端 PCG 内容的签名公钥（ECDSA P-256，Base64 SubjectPublicKeyInfo）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 这里只放**公钥**。私钥在签发侧（内容出包工具 / Silo 的场景文档签名），泄露公钥不构成风险；
    /// 反过来，把私钥或对称密钥编进客户端才是把"防伪"直接作废。
    /// </para>
    /// <para>
    /// <b>私钥在仓库外，本机路径：</b><c>%USERPROFILE%\.hundun\pcg-scene-signing-key.pem</c>
    /// （2026-12-10 核对：它的公钥与这里的常量逐字相同，指纹 <see cref="KeyId"/> 也对得上）。
    /// Silo 用 <c>PcgScene:SigningKeyFile</c> 或环境变量 <c>HUNDUN_PCG_SIGNING_KEY_FILE</c> 指过去，
    /// 出包工具用 <c>--key</c> 或同一个环境变量。正式服必须换掉这把钥匙。
    /// </para>
    /// <para>
    /// 轮换步骤：签发侧换私钥 → 用 <c>PcgSceneSignature.TryExportPublicKey</c> 导出新公钥 →
    /// 替换本常量与 <see cref="KeyId"/> → 重新发布客户端。客户端不认识新公钥时会**拒绝落地**
    /// 并留一条拒绝审计（日志里是"密钥指纹不认识"），而不是安静地显示旧世界——这条失败是可见的，
    /// 属于可接受的轮换代价。
    /// </para>
    /// <para>
    /// <see cref="KeyId"/> 是公钥指纹：<c>SHA-256(SubjectPublicKeyInfo)</c> 的前 8 字节、小写十六进制
    /// （与 <c>PcgSceneSignature.TryKeyIdFromPrivateKey</c> 同一算法）。它不是安全边界，只是让
    /// "包是谁签的"能在日志里对上；<b>换了公钥必须同时换它</b>，否则审计会把两把钥匙记成一把。
    /// 出包工具每次签完都会拿这两者与锚比对，不一致就明说"客户端会拒收"。
    /// </para>
    /// </remarks>
    public static class PcgSceneTrust
    {
        /// <summary>签名公钥（Base64 SubjectPublicKeyInfo）。</summary>
        public const string PublicKeyBase64 =
            "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAENLOeu+xWuUDmiK+d748ZZKfAQjAg/D61ZsMNrQMMlzcCwKuXKbGaLfmiRaofohfJ5FdSrk+IEAelp+xvLNBvrg==";

        /// <summary>对应公钥指纹，仅用于日志/审计对账。</summary>
        public const string KeyId = "34a84e00af6fabe5";
    }
}
