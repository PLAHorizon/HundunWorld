using Horizon.Core.Options;
using IdentityModel.Client;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Net.Http;
using System.Net.Security;

namespace Horizon.WebApi.Identity
{
    public static class StartupExtenstion
    {
        /// <summary>
        /// WebApi 内部访问 IdentityServer（发现文档 / token / refresh）使用的命名 HttpClient。
        /// 开发环境允许它仅对回环与 Authority 主机跳过自签证书校验，避免服务端调用自身 HTTPS 时
        /// 因未信任 cert-2026-11-07.pfx 而拿不到 token_endpoint，最终报 "invalid request URI"。
        /// </summary>
        public const string InternalHttpClientName = "identity-internal";

        /// <summary>
        /// Identity 认证授权配置
        /// </summary>
        /// <param name="service"></param>
        /// <param name="configuration"></param>
        /// <param name="authentication">认证配置字符</param>
        /// <param name="authorization">授权配置字符</param>
        /// <returns></returns>
        public static IServiceCollection AddIdentityServer(this IServiceCollection service, IConfiguration configuration, string authentication, string authorization)
        {

            service.Configure<AuthenticationOptions>(configuration.GetSection(authentication))
                   .Configure<AuthorizationOptions>(configuration.GetSection(authorization));
            var ao = configuration.GetSection(authentication).Get<AuthenticationOptions>();
            var azo = configuration.GetSection(authorization).Get<AuthorizationOptions>();

            service.AddIdentityServer(s =>
            {
                s.IssuerUri = azo.Authority;
            })
                //.AddSigningCredential("iHuaxiaX.rsa")
                .AddDeveloperSigningCredential(true, filename: "iHuaxiaX.rsa")
                .AddInMemoryIdentityResources(Config.GetIdentityResources())
                .AddInMemoryApiScopes(Config.GetScopes())
                .AddInMemoryApiResources(Config.GetApis())
                .AddInMemoryClients(Config.GetClients())
                .AddResourceOwnerValidator<ResourceOwnerPasswordValidator>()
                .AddProfileService<UserProfileService>();

            //context.Services.AddSingleton<IDeviceFlowStore, RedisDeviceFlowStore>();
            //context.Services.AddSingleton<IPersistedGrantStore, RedisPersistedGrantStore>();

            service.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddJwtBearer(options =>
                {

                    options.Authority = azo.Authority;
                    options.Audience = azo.Audience;
                    options.RequireHttpsMetadata = true;
                    options.TokenValidationParameters.ClockSkew = TimeSpan.FromSeconds(10);//滑动时间
                });

            // 仅开发环境生效：允许内部 IdentityServer 调用信任本机自签证书。
            // 生产环境该配置缺失时保持默认严格校验，不降低安全性。
            var allowUntrustedCertificate = configuration.GetValue<bool>("IdentityServer:AllowUntrustedCertificate", false);
            var authorityHost = ResolveAuthorityHost(azo.Authority);
            service.AddHttpClient(InternalHttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
                {
                    ServerCertificateCustomValidationCallback = (request, certificate, chain, errors) =>
                    {
                        if (errors == SslPolicyErrors.None)
                        {
                            return true;
                        }

                        if (!allowUntrustedCertificate || request?.RequestUri == null)
                        {
                            return false;
                        }

                        var host = request.RequestUri.Host;
                        return IsLoopbackHost(host)
                               || (authorityHost != null && string.Equals(host, authorityHost, StringComparison.OrdinalIgnoreCase));
                    }
                });

            service.AddSingleton<IDiscoveryCache>(r =>
            {
                var factory = r.GetRequiredService<IHttpClientFactory>();
                return new DiscoveryCache(
                    azo.Authority,
                    () => factory.CreateClient(InternalHttpClientName),
                    new DiscoveryPolicy { RequireHttps = true });
            });
            return service;
        }

        private static string ResolveAuthorityHost(string authority)
        {
            if (string.IsNullOrWhiteSpace(authority))
            {
                return null;
            }

            try
            {
                return new Uri(authority).Host;
            }
            catch
            {
                return null;
            }
        }

        private static bool IsLoopbackHost(string host)
        {
            return string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(host, "::1", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(host, "[::1]", StringComparison.OrdinalIgnoreCase);
        }
    }
}
