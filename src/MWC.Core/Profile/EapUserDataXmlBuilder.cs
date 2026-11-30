using System;
using System.Xml.Linq;
using MWC.Core.Models;

namespace MWC.Core.Profile;

/// <summary>
/// Windows WLAN API (<c>WlanSetProfileEapXmlUserData</c>) へ渡す
/// <c>EapHostUserCredentials</c> XML の純粋ビルダー。
///
/// 対象方式:
///   - <see cref="EapType.PEAP_MSCHAPv2"/> (Type 25, AuthorId 0, inner Type 26)
///   - <see cref="EapType.EAP_TTLS"/> (Type 21, AuthorId 311, inner MSCHAPv2)
///
/// 設計方針:
///   - 必ず <see cref="XElement"/> で構築し、資格情報に含まれる XML 特殊文字
///     (<c>&lt;</c>, <c>&gt;</c>, <c>&amp;</c>, <c>&quot;</c>, <c>&apos;</c>) を自動エスケープする
///   - パスワードはメモリ上でのみ扱い、例外メッセージへ一切含めない
///   - 仕様根拠:
///     https://learn.microsoft.com/en-us/windows/win32/eaphost/peap-ms-chapv2-user-properties
///     https://learn.microsoft.com/en-us/windows/win32/api/wlanapi/nf-wlanapi-wlansetprofileeapxmluserdata
/// </summary>
public static class EapUserDataXmlBuilder
{
    private const int AUTHOR_ID_DEFAULT   = 0;
    private const int AUTHOR_ID_MICROSOFT = 311;

    private static readonly XNamespace EapHostUserCredNs = "http://www.microsoft.com/provisioning/EapHostUserCredentials";
    private static readonly XNamespace EapCommonNs       = "http://www.microsoft.com/provisioning/EapCommon";
    private static readonly XNamespace BaseEapMethodNs   = "http://www.microsoft.com/provisioning/BaseEapMethodUserCredentials";
    private static readonly XNamespace EapUserV1Ns       = "http://www.microsoft.com/provisioning/EapUserPropertiesV1";
    private static readonly XNamespace XsiNs             = "http://www.w3.org/2001/XMLSchema-instance";
    private static readonly XNamespace BaseEapUserV1Ns   = "http://www.microsoft.com/provisioning/BaseEapUserPropertiesV1";
    private static readonly XNamespace MsPeapUserV1Ns    = "http://www.microsoft.com/provisioning/MsPeapUserPropertiesV1";
    private static readonly XNamespace MsChapV2UserV1Ns  = "http://www.microsoft.com/provisioning/MsChapV2UserPropertiesV1";
    private static readonly XNamespace EapTtlsUserV1Ns   = "http://www.microsoft.com/provisioning/EapTtlsUserPropertiesV1";

    /// <summary>
    /// 指定されたプロファイル仕様に対して EAP ユーザー資格情報 XML の登録が必要かを判定する。
    /// Enterprise 認証かつ PEAP-MSCHAPv2 / EAP-TTLS かつユーザー名・パスワードが共に与えられている場合のみ true。
    /// </summary>
    public static bool RequiresUserData(WifiProfileSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);

        if (!IsEnterpriseAuth(spec.Auth))
            return false;

        return spec.EapType is EapType.PEAP_MSCHAPv2 or EapType.EAP_TTLS
            && !string.IsNullOrEmpty(spec.Username)
            && !string.IsNullOrEmpty(spec.Password);
    }

    /// <summary>
    /// <see cref="WifiProfileSpec"/> から Windows EAPHost User Credentials XML を生成する。
    /// 例外メッセージには資格情報の値を含めない。
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="spec"/> が null の場合</exception>
    /// <exception cref="ArgumentException">Enterprise 以外、または必須資格情報が欠落/不正な場合</exception>
    /// <exception cref="NotSupportedException">資格情報 XML 非対応の EAP 方式 (EAP-TLS / EAP-AKA 等) の場合</exception>
    public static string Build(WifiProfileSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);

        if (!IsEnterpriseAuth(spec.Auth))
            throw new ArgumentException(
                "EAP user data requires an Enterprise authentication method.", nameof(spec));

        var eapType = spec.EapType ?? throw new ArgumentException(
            "EAP type is required to build EAP user data.", nameof(spec));

        if (eapType is not (EapType.PEAP_MSCHAPv2 or EapType.EAP_TTLS))
            throw new NotSupportedException(
                $"EAP user data XML is not supported for EAP type {eapType}.");

        if (string.IsNullOrEmpty(spec.Username) || string.IsNullOrEmpty(spec.Password))
            throw new ArgumentException(
                "EAP user data requires both username and password.", nameof(spec));

        ValidateXmlSafe(spec.Username, "username");
        ValidateXmlSafe(spec.Password, "password");
        if (!string.IsNullOrEmpty(spec.Domain))
            ValidateXmlSafe(spec.Domain, "domain");

        var root = eapType switch
        {
            EapType.PEAP_MSCHAPv2 => BuildPeapMsChapV2(spec),
            EapType.EAP_TTLS      => BuildEapTtls(spec),
            _ => throw new NotSupportedException($"EAP user data XML is not supported for EAP type {eapType}.")
        };

        var doc = new XDocument(new XDeclaration("1.0", "UTF-8", null), root);
        return doc.Declaration + Environment.NewLine + root.ToString();
    }

    private static bool IsEnterpriseAuth(AuthMethod auth) =>
        auth is AuthMethod.WPA2Enterprise
             or AuthMethod.WPA3Enterprise
             or AuthMethod.WPA3Enterprise192;

    private static void ValidateXmlSafe(string value, string fieldLabel)
    {
        foreach (var c in value)
        {
            if (char.IsControl(c) && c is not ('\t' or '\n' or '\r'))
                throw new ArgumentException(
                    $"EAP {fieldLabel} contains an unsupported control character.", fieldLabel);
        }
    }

    private static XElement BuildPeapMsChapV2(WifiProfileSpec spec)
    {
        // Phase 1 の外部ルーティング ID: --domain (匿名 ID) が明示されていればそれを使い、
        // 未指定時は実ユーザー名を用いる (ProfileXmlBuilder の PeapExtensions と整合)。
        var routingIdentity = !string.IsNullOrEmpty(spec.Domain) ? spec.Domain : spec.Username!;

        return new XElement(EapHostUserCredNs + "EapHostUserCredentials",
            new XAttribute(XNamespace.Xmlns + "eapCommon", EapCommonNs.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "baseEap", BaseEapMethodNs.NamespaceName),
            new XElement(EapHostUserCredNs + "EapMethod",
                new XElement(EapCommonNs + "Type", (int)EapType.PEAP_MSCHAPv2),
                new XElement(EapCommonNs + "AuthorId", AUTHOR_ID_DEFAULT)),
            new XElement(EapHostUserCredNs + "Credentials",
                new XAttribute(XNamespace.Xmlns + "eapUser", EapUserV1Ns.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "xsi", XsiNs.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "baseEap", BaseEapUserV1Ns.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "MsPeap", MsPeapUserV1Ns.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "MsChapV2", MsChapV2UserV1Ns.NamespaceName),
                new XElement(BaseEapUserV1Ns + "Eap",
                    new XElement(BaseEapUserV1Ns + "Type", (int)EapType.PEAP_MSCHAPv2),
                    new XElement(MsPeapUserV1Ns + "EapType",
                        new XElement(MsPeapUserV1Ns + "RoutingIdentity", routingIdentity),
                        new XElement(BaseEapUserV1Ns + "Eap",
                            new XElement(BaseEapUserV1Ns + "Type", 26),
                            new XElement(MsChapV2UserV1Ns + "EapType",
                                new XElement(MsChapV2UserV1Ns + "Username", spec.Username!),
                                new XElement(MsChapV2UserV1Ns + "Password", spec.Password!),
                                new XElement(MsChapV2UserV1Ns + "LogonDomain", string.Empty)))))));
    }

    private static XElement BuildEapTtls(WifiProfileSpec spec)
    {
        return new XElement(EapHostUserCredNs + "EapHostUserCredentials",
            new XAttribute(XNamespace.Xmlns + "eapCommon", EapCommonNs.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "baseEap", BaseEapMethodNs.NamespaceName),
            new XElement(EapHostUserCredNs + "EapMethod",
                new XElement(EapCommonNs + "Type", (int)EapType.EAP_TTLS),
                new XElement(EapCommonNs + "AuthorId", AUTHOR_ID_MICROSOFT)),
            new XElement(EapHostUserCredNs + "Credentials",
                new XElement(EapTtlsUserV1Ns + "EapTtls",
                    new XElement(EapTtlsUserV1Ns + "Username", spec.Username!),
                    new XElement(EapTtlsUserV1Ns + "Password", spec.Password!))));
    }
}
