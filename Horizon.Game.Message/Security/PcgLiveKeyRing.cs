using System;
using System.Collections.Generic;

namespace Horizon.Game.Message.Security;

/// <summary>
/// 内容包签发公钥环：支持密钥轮换时客户端同时认识新旧多把公钥，按包里的 KeyId 选钥匙。
/// </summary>
public static class PcgLiveKeyRing
{
    /// <summary>
    /// 从钥匙环里挑出该用的公钥。返回 false 表示挑不出来（策略应 fail-closed）。
    /// </summary>
    public static bool TrySelect(IReadOnlyDictionary<string, string> keys, string keyId, out string publicKey, out string error)
    {
        publicKey = string.Empty;
        error = null;

        if (keys == null || keys.Count == 0)
        {
            error = "公钥环为空。";
            return false;
        }

        if (!string.IsNullOrEmpty(keyId) && keys.TryGetValue(keyId, out string matched) && !string.IsNullOrEmpty(matched))
        {
            publicKey = matched;
            return true;
        }

        if (string.IsNullOrEmpty(keyId) && keys.Count == 1)
        {
            foreach (var pair in keys)
            {
                if (!string.IsNullOrEmpty(pair.Value))
                {
                    publicKey = pair.Value;
                    return true;
                }
            }
        }

        if (!string.IsNullOrEmpty(keyId))
            error = $"公钥环里没有指纹 {keyId} 对应的钥匙。";
        else
            error = "包没有携带密钥指纹，而公钥环里不止一把钥匙，无法判定该用哪一把。";

        return false;
    }

    /// <summary>
    /// 用钥匙环验签一份内容包。先选钥匙，再走 PcgLivePackSignature。
    /// </summary>
    public static bool TryVerify(
        IReadOnlyDictionary<string, string> keys, string keyId,
        int revision, string contentHash, string canonicalDocument, string signature, out string error)
    {
        if (!TrySelect(keys, keyId, out string publicKey, out error))
            return false;

        return PcgLivePackSignature.TryVerify(publicKey, revision, contentHash, canonicalDocument, signature, out error);
    }
}