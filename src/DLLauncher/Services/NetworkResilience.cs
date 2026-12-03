using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace DLLauncher.Services;

/// <summary>
/// Provides exponential-backoff retries, per-attempt timeouts, offline detection,
/// and human-readable Russian error messages for all HTTP operations.
/// </summary>
public static class NetworkResilience
{
    public static bool CheckOnline()
    {
        try
        {
            return NetworkInterface.GetIsNetworkAvailable();
        }
        catch
        {
            return true;
        }
    }

    public static async Task<T> ExecuteWithRetryAsync<T>(
        Func<CancellationToken, Task<T>> action,
        int maxAttempts = 3,
        int timeoutSeconds = 15,
        CancellationToken ct = default)
    {
        Exception? lastEx = null;
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attemptCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

            try
            {
                return await action(attemptCts.Token);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (IsTransient(ex) && attempt < maxAttempts - 1)
            {
                lastEx = ex;
                var delayMs = attempt == 0 ? 400 : 900;
                await Task.Delay(delayMs, ct);
            }
            catch (Exception ex)
            {
                lastEx = ex;
                break;
            }
        }

        throw lastEx ?? new IOException("Сетевой запрос не выполнен.");
    }

    public static bool IsTransient(Exception ex)
    {
        if (ex is TaskCanceledException or TimeoutException or SocketException or IOException)
            return true;

        if (ex is HttpRequestException hre)
        {
            return hre.StatusCode is null
                or HttpStatusCode.RequestTimeout
                or HttpStatusCode.TooManyRequests
                or HttpStatusCode.InternalServerError
                or HttpStatusCode.BadGateway
                or HttpStatusCode.ServiceUnavailable
                or HttpStatusCode.GatewayTimeout;
        }

        return false;
    }

    public static string FormatFriendlyError(Exception ex)
    {
        if (!CheckOnline())
            return "Нет подключения к интернету. Доступен офлайн-запуск установленных версий.";

        return ex switch
        {
            TaskCanceledException => "Превышено время ожидания ответа от сервера. Проверьте соединение.",
            HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } =>
                "Ошибка доступа или истекла сессия. Попробуйте войти в аккаунт заново.",
            HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } =>
                "Сервер временно ограничил число запросов. Повторите через минуту.",
            HttpRequestException { StatusCode: >= HttpStatusCode.InternalServerError } =>
                "Удалённый сервер временно недоступен, попробуйте позже.",
            HttpRequestException =>
                "Не удалось подключиться к серверу. Проверьте интернет или включите зеркало BMCLAPI в Настройках.",
            _ => ex.Message
        };
    }
}
