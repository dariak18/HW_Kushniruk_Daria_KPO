using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace VyshBuild.Shared;

public sealed class DependencyException(string service, int status, string message)
    : Exception(message)
{
    public string Service { get; } = service;
    public int Status { get; } = status;
}

public static class HttpSupport
{
    public static void ConfigureApi(this WebApplicationBuilder builder)
    {
        builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = Limits.RequestBytes);
        builder.Services.Configure<FormOptions>(options => options.MultipartBodyLengthLimit = Limits.RequestBytes);
    }

    public static void UseApiErrors(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            try { await next(context); }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
            catch (DependencyException exception)
            {
                await Results.Problem(statusCode: exception.Status, title: "Ошибка зависимого сервиса",
                    detail: exception.Message, extensions: new Dictionary<string, object?>
                    { ["service"] = exception.Service }).ExecuteAsync(context);
            }
            catch (BadHttpRequestException exception)
            {
                await Results.Problem(statusCode: exception.StatusCode, title: "Некорректный запрос",
                    detail: exception.Message).ExecuteAsync(context);
            }
            catch (Exception exception) when (exception is InvalidDataException or JsonException)
            {
                await Results.Problem(statusCode: 400, title: "Некорректные данные",
                    detail: "Проверьте формат запроса и размер файла.").ExecuteAsync(context);
            }
            catch (Exception exception)
            {
                app.Logger.LogError(exception, "Request failed: {TraceId}", context.TraceIdentifier);
                await Results.Problem(statusCode: 500, title: "Ошибка сервера",
                    detail: "Не удалось выполнить операцию. Проверьте журнал сервиса.",
                    extensions: new Dictionary<string, object?> { ["traceId"] = context.TraceIdentifier })
                    .ExecuteAsync(context);
            }
        });
    }

    public static async Task<HttpResponseMessage> SendCheckedAsync(this HttpClient client,
        HttpRequestMessage request, string service, CancellationToken cancellationToken, bool allowNotFound = false)
    {
        try
        {
            var response = await client.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode || (allowNotFound && response.StatusCode == HttpStatusCode.NotFound)) return response;
            var status = response.StatusCode == HttpStatusCode.ServiceUnavailable ? 503
                : response.StatusCode == HttpStatusCode.GatewayTimeout ? 504 : 502;
            response.Dispose();
            throw new DependencyException(service, status,
                $"Сервис {service} не выполнил запрос. Повторите попытку позже.");
        }
        catch (HttpRequestException)
        {
            throw new DependencyException(service, 503, $"Сервис {service} недоступен. Повторите попытку позже.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new DependencyException(service, 504, $"Сервис {service} не ответил за отведённое время.");
        }
    }

    public static async Task<T> ReadRequiredAsync<T>(this HttpResponseMessage response,
        string service, CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(cancellationToken)
                ?? throw new JsonException();
        }
        catch (JsonException)
        {
            throw new DependencyException(service, 502, $"Сервис {service} вернул некорректный ответ.");
        }
    }
}
