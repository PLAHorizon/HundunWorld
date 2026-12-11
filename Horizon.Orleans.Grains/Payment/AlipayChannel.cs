using Alipay.AopSdk.Core;
using Alipay.AopSdk.Core.Domain;
using Alipay.AopSdk.Core.Request;
using Alipay.AopSdk.Core.Util;
using Horizon.Game.Message.Network;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Horizon.Orleans.Grains.Payment
{
    public class AlipaySettings
    {
        public string AppId { get; set; } = "";
        public string PrivateKey { get; set; } = "";
        public string AlipayPublicKey { get; set; } = "";
        public string NotifyUrl { get; set; } = "";
        public string ReturnUrl { get; set; } = "";
        public bool IsSandbox { get; set; }
    }

    public class AlipayChannel : IPaymentChannel
    {
        private readonly ILogger<AlipayChannel> _logger;
        private DefaultAopClient? _client;
        private readonly object _clientLock = new();
        private readonly string _privateKey;
        private readonly string _alipayPublicKey;
        private readonly string _notifyUrl;
        private readonly string _returnUrl;
        private readonly string _serverUrl;
        private readonly string _appId;

        // 单次网关请求超时时间
        private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
        // 网络异常时的最大尝试次数（含首次）
        private const int MaxAttempts = 3;

        public PaymentChannel ChannelType => PaymentChannel.Alipay;

        public AlipayChannel(ILogger<AlipayChannel> logger, string appId, string privateKey, string alipayPublicKey, string notifyUrl, string returnUrl, bool isSandbox = false)
        {
            _logger = logger;
            _appId = appId;
            _privateKey = privateKey;
            _alipayPublicKey = alipayPublicKey;
            _notifyUrl = notifyUrl;
            _returnUrl = returnUrl;
            _serverUrl = isSandbox
                ? "https://openapi-sandbox.dl.alipaydev.com/gateway.do"
                : "https://openapi.alipay.com/gateway.do";
        }

        private DefaultAopClient GetClient()
        {
            if (_client != null) return _client;
            lock (_clientLock)
            {
                if (_client != null) return _client;
                _client = new DefaultAopClient(_serverUrl, _appId, _privateKey, "json", "1.0", "RSA2", _alipayPublicKey, "UTF-8");
                return _client;
            }
        }

        /// <summary>
        /// 执行支付宝网关调用：限制单次请求耗时，并对网络类瞬时异常做指数退避重试。
        /// 支付宝返回的业务错误（IsError）不重试，仍由调用方按业务语义处理。
        /// </summary>
        private async Task<T> ExecuteWithRetryAsync<T>(Func<T> action, string operation, string? transactionNo = null) where T : class
        {
            for (var attempt = 1; ; attempt++)
            {
                // SDK 的 Execute 是同步阻塞实现（内部 AsyncContext.Run），放到线程池执行以便施加超时
                var task = Task.Run(action);
                try
                {
                    return await task.WaitAsync(RequestTimeout);
                }
                catch (Exception ex)
                {
                    var transient = IsTransientNetworkError(ex);
                    // 超时后底层请求仍会继续跑完，这里观察其后续异常，避免未被观察的任务异常
                    ObserveFault(task);

                    if (!transient || attempt >= MaxAttempts)
                    {
                        if (transient)
                        {
                            _logger.LogError(ex, "支付宝{Operation}网络异常，已尝试 {Attempts} 次仍失败: TransactionNo={TransactionNo}",
                                operation, attempt, transactionNo);
                        }
                        throw;
                    }

                    var delay = TimeSpan.FromMilliseconds(300 * (1 << (attempt - 1)));
                    _logger.LogWarning(ex, "支付宝{Operation}网络异常，{Delay}ms 后重试（{Attempt}/{MaxAttempts}）: TransactionNo={TransactionNo}",
                        operation, delay.TotalMilliseconds, attempt, MaxAttempts, transactionNo);
                    await Task.Delay(delay);
                }
            }
        }

        /// <summary>
        /// 判断异常链中是否包含网络类瞬时故障（DNS 解析失败、连接失败、超时等）
        /// </summary>
        private static bool IsTransientNetworkError(Exception ex)
        {
            for (Exception? e = ex; e != null; e = e.InnerException)
            {
                if (e is HttpRequestException || e is SocketException || e is WebException
                    || e is TimeoutException || e is TaskCanceledException)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 观察已放弃等待的任务的异常，避免 TaskScheduler.UnobservedTaskException
        /// </summary>
        private static void ObserveFault(Task task)
        {
            _ = task.ContinueWith(t => _ = t.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        public async Task<PrepayResult> CreatePrepayAsync(long orderId, string orderNo, decimal amount, string description, PaymentScene scene = PaymentScene.Native)
        {
            try
            {
                // 商户配置完整性校验：密钥缺失时给出明确错误（而非底层签名异常）
                if (string.IsNullOrEmpty(_appId) || string.IsNullOrEmpty(_privateKey))
                {
                    return new PrepayResult
                    {
                        Success = false,
                        ErrorMessage = "支付宝商户配置缺失（AppId/应用私钥），请检查 Silo 端 AlipaySettings 配置"
                    };
                }

                switch (scene)
                {
                    case PaymentScene.Wap:
                    {
                        var request = new AlipayTradeWapPayRequest();
                        request.SetNotifyUrl(_notifyUrl);
                        request.SetReturnUrl(_returnUrl);
                        request.SetBizModel(new AlipayTradeWapPayModel
                        {
                            OutTradeNo = orderNo,
                            TotalAmount = amount.ToString("0.00"),
                            Subject = description,
                            ProductCode = "QUICK_WAP_WAY"
                        });
                        var response = await Task.Run(() => GetClient().SdkExecute(request));
                        var payUrl = $"{_serverUrl}?{response.Body}";
                        return new PrepayResult
                        {
                            Success = true,
                            PrepayId = orderNo,
                            PayUrl = payUrl
                        };
                    }
                    case PaymentScene.App:
                    {
                        var request = new AlipayTradeAppPayRequest();
                        request.SetNotifyUrl(_notifyUrl);
                        request.SetBizModel(new AlipayTradeAppPayModel
                        {
                            OutTradeNo = orderNo,
                            TotalAmount = amount.ToString("0.00"),
                            Subject = description,
                            ProductCode = "QUICK_MSECURITY_PAY"
                        });
                        var response = await Task.Run(() => GetClient().SdkExecute(request));
                        var orderInfo = response.Body ?? "";
                        if (string.IsNullOrEmpty(orderInfo))
                        {
                            return new PrepayResult
                            {
                                Success = false,
                                ErrorMessage = "支付宝 App 下单成功但未返回签名串"
                            };
                        }
                        return new PrepayResult
                        {
                            Success = true,
                            PrepayId = orderNo,
                            PayUrl = orderInfo,
                            // 客户端拉起参数：orderString（已含 RSA2 签名），客户端拼 alipays scheme 拉起支付宝收银台
                            PayParams = "{\"orderInfo\":\"" + orderInfo.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"}"
                        };
                    }
                    default:
                    {
                        var request = new AlipayTradePagePayRequest();
                        request.SetNotifyUrl(_notifyUrl);
                        request.SetReturnUrl(_returnUrl);
                        request.SetBizModel(new AlipayTradePagePayModel
                        {
                            OutTradeNo = orderNo,
                            TotalAmount = amount.ToString("0.00"),
                            Subject = description,
                            ProductCode = "FAST_INSTANT_TRADE_PAY",
                            QrPayMode = "2"
                        });
                        var response = await Task.Run(() => GetClient().SdkExecute(request));
                        var payUrl = $"{_serverUrl}?{response.Body}";
                        return new PrepayResult
                        {
                            Success = true,
                            PrepayId = orderNo,
                            PayUrl = payUrl
                        };
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "支付宝预下单失败: OrderNo={OrderNo}, Scene={Scene}", orderNo, scene);
                return new PrepayResult
                {
                    Success = false,
                    ErrorMessage = ex.Message
                };
            }
        }

        Task<PaymentCallbackResult> IPaymentChannel.HandleCallbackAsync(string callbackData)
        {
            try
            {
                var dict = new Dictionary<string, string>();
                var json = Newtonsoft.Json.Linq.JObject.Parse(callbackData);
                foreach (var prop in json.Properties())
                {
                    dict[prop.Name] = prop.Value.ToString();
                }
                return HandleCallbackAsync(dict);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "支付宝回调处理异常");
                return Task.FromResult(new PaymentCallbackResult { Success = false, RawData = callbackData });
            }
        }

        public Task<PaymentCallbackResult> HandleCallbackAsync(Dictionary<string, string> dict)
        {
            try
            {
                var verified = AlipaySignature.RSACheckV1(dict, _alipayPublicKey, "UTF-8", "RSA2", false);
                if (!verified)
                {
                    _logger.LogWarning("支付宝回调签名验证失败");
                    return Task.FromResult(new PaymentCallbackResult { Success = false });
                }

                if (!dict.TryGetValue("trade_status", out var tradeStatus) || tradeStatus != "TRADE_SUCCESS")
                {
                    _logger.LogInformation("支付宝回调trade_status非TRADE_SUCCESS: {TradeStatus}", tradeStatus);
                    return Task.FromResult(new PaymentCallbackResult { Success = false });
                }

                if (dict.TryGetValue("app_id", out var callbackAppId) && callbackAppId != _appId)
                {
                    _logger.LogWarning("支付宝回调app_id不匹配: CallbackAppId={CallbackAppId}, ExpectedAppId={ExpectedAppId}", callbackAppId, _appId);
                    return Task.FromResult(new PaymentCallbackResult { Success = false });
                }

                dict.TryGetValue("out_trade_no", out var outTradeNo);
                dict.TryGetValue("trade_no", out var tradeNo);
                dict.TryGetValue("total_amount", out var totalAmountStr);
                dict.TryGetValue("gmt_payment", out var gmtPaymentStr);
                dict.TryGetValue("notify_id", out var notifyId);

                var amount = decimal.TryParse(totalAmountStr, out var amt) ? amt : 0;
                var paidAt = DateTime.TryParse(gmtPaymentStr, out var dt) ? (DateTime?)dt : null;

                return Task.FromResult(new PaymentCallbackResult
                {
                    Success = true,
                    TransactionNo = outTradeNo ?? "",
                    ChannelTransactionNo = tradeNo ?? "",
                    Amount = amount,
                    PaidAt = paidAt,
                    NotifyId = notifyId ?? ""
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "支付宝回调处理异常");
                return Task.FromResult(new PaymentCallbackResult { Success = false });
            }
        }

        public async Task<PaymentQueryResult> QueryPaymentStatusAsync(string transactionNo)
        {
            try
            {
                var client = GetClient();
                var request = new AlipayTradeQueryRequest();
                request.SetBizModel(new AlipayTradeQueryModel
                {
                    OutTradeNo = transactionNo
                });

                var response = await ExecuteWithRetryAsync(() => client.Execute(request), "查询", transactionNo);
                if (response.IsError)
                {
                    _logger.LogWarning("支付宝查询失败: {Code}-{SubCode}-{SubMsg}", response.Code, response.SubCode, response.SubMsg);
                    return new PaymentQueryResult { Success = false };
                }

                var status = response.TradeStatus switch
                {
                    "WAIT_BUYER_PAY" => 0,
                    "TRADE_SUCCESS" => 1,
                    "TRADE_CLOSED" => 2,
                    _ => 0
                };

                return new PaymentQueryResult
                {
                    Success = true,
                    Status = status,
                    ChannelTransactionNo = response.TradeNo ?? "",
                    Amount = decimal.TryParse(response.TotalAmount, out var amt) ? amt : 0,
                    PaidAt = DateTime.TryParse(response.SendPayDate, out var paidAt) ? (DateTime?)paidAt : null
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "支付宝查询异常: TransactionNo={TransactionNo}", transactionNo);
                return new PaymentQueryResult { Success = false };
            }
        }

        public async Task<bool> CloseTransactionAsync(string transactionNo)
        {
            try
            {
                var client = GetClient();
                var request = new AlipayTradeCloseRequest();
                request.SetBizModel(new AlipayTradeCloseModel
                {
                    OutTradeNo = transactionNo
                });
                var response = await ExecuteWithRetryAsync(() => client.Execute(request), "关单", transactionNo);
                if (response.IsError)
                {
                    _logger.LogWarning("支付宝关单失败: {Code}-{SubCode}-{SubMsg}", response.Code, response.SubCode, response.SubMsg);
                    return false;
                }
                _logger.LogInformation("支付宝关单成功: TransactionNo={TransactionNo}", transactionNo);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "支付宝关单异常: TransactionNo={TransactionNo}", transactionNo);
                return false;
            }
        }

        public async Task<RefundResult> RefundAsync(string transactionNo, decimal refundAmount, string reason)
        {
            try
            {
                var outRequestNo = $"{transactionNo}_refund_{Guid.NewGuid():N}";
                var request = new AlipayTradeRefundRequest();
                request.SetBizModel(new AlipayTradeRefundModel
                {
                    OutTradeNo = transactionNo,
                    RefundAmount = refundAmount.ToString("0.00"),
                    RefundReason = reason,
                    OutRequestNo = outRequestNo
                });

                var response = await ExecuteWithRetryAsync(() => GetClient().Execute(request), "退款", transactionNo);
                if (response.IsError)
                {
                    _logger.LogWarning("支付宝退款失败: {Code}-{SubCode}-{SubMsg}", response.Code, response.SubCode, response.SubMsg);
                    return new RefundResult
                    {
                        Success = false,
                        ErrorMessage = $"{response.SubCode}-{response.SubMsg}"
                    };
                }

                return new RefundResult
                {
                    Success = true,
                    ChannelRefundNo = outRequestNo
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "支付宝退款异常: TransactionNo={TransactionNo}", transactionNo);
                return new RefundResult
                {
                    Success = false,
                    ErrorMessage = ex.Message
                };
            }
        }
    }
}
