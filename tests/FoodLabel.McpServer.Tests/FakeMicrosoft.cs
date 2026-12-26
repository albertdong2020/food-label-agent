using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace FoodLabel.McpServer.Tests;

/// <summary>假的 Microsoft 登录：有自己的签名密钥。server 用真正的代码检查它发的 token。</summary>
public sealed class FakeMicrosoft
{
    public const string Tenant = "11111111-1111-1111-1111-111111111111", Client = "22222222-2222-2222-2222-222222222222", Albert = "33333333-3333-3333-3333-333333333333";
    private const string Issuer = $"https://login.microsoftonline.com/{Tenant}/v2.0";

    private readonly RsaSecurityKey _key = NewKey();

    public static RsaSecurityKey NewKey() => new(RSA.Create(2048)) { KeyId = "key" };

    public void Configure(OpenIdConnectOptions options)
    {
        var configuration = new OpenIdConnectConfiguration { Issuer = Issuer, AuthorizationEndpoint = "https://login.microsoftonline.com/authorize" };
        configuration.SigningKeys.Add(_key);
        options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
    }

    public string Token(string? nonce, string account = Albert, string tenant = Tenant, string issuer = Issuer, string audience = Client, int minutes = 60, SecurityKey? key = null)
    {
        var now = DateTime.UtcNow;
        Dictionary<string, object> claims = new() { ["sub"] = "subject", ["oid"] = account, ["tid"] = tenant };
        if (nonce is not null) claims["nonce"] = nonce;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer, Audience = audience, Claims = claims, IssuedAt = now.AddHours(-2), NotBefore = now.AddHours(-2), Expires = now.AddMinutes(minutes),
            SigningCredentials = new SigningCredentials(key ?? _key, SecurityAlgorithms.RsaSha256)
        });
    }
}
