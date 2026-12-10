using System.Text.Json;
using System.Text.Json.Nodes;
using Yarp.ReverseProxy.Configuration;

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(k =>
{
    k.Limits.MaxRequestBodySize = 200 * 1024 * 1024;
});

var reservationUrl = builder.Configuration["Services:ReservationUrl"]
    ?? builder.Configuration["RESERVATION_SERVICE_URL"]
    ?? "http://localhost:5001";

var orderSagaUrl = builder.Configuration["Services:OrderSagaUrl"]
    ?? builder.Configuration["ORDER_SAGA_SERVICE_URL"];

var paymentUrl = builder.Configuration["Services:PaymentUrl"]
    ?? builder.Configuration["PAYMENT_SERVICE_URL"];

var routes = new List<RouteConfig>
{
    new()
    {
        RouteId = "listar-assentos",
        ClusterId = "reservation-cluster",
        Match = new RouteMatch { Path = "/eventos/{**catch-all}" }
    },
    new()
    {
        RouteId = "reservas-criar",
        ClusterId = "reservation-cluster",
        Match = new RouteMatch { Path = "/reservas", Methods = ["POST"] }
    },
    new()
    {
        RouteId = "reservas-consultar",
        ClusterId = "reservation-cluster",
        Match = new RouteMatch { Path = "/reservas/{reservaId}", Methods = ["GET"] }
    }
};

var clusters = new List<ClusterConfig>
{
    new()
    {
        ClusterId = "reservation-cluster",
        Destinations = new Dictionary<string, DestinationConfig>
        {
            ["reservation"] = new() { Address = reservationUrl }
        }
    }
};

if (!string.IsNullOrWhiteSpace(orderSagaUrl))
{
    routes.Add(new RouteConfig
    {
        RouteId = "reservas-pagar",
        ClusterId = "order-saga-cluster",
        Match = new RouteMatch { Path = "/reservas/{reservaId}/pagamento", Methods = ["POST"] }
    });

    clusters.Add(new ClusterConfig
    {
        ClusterId = "order-saga-cluster",
        Destinations = new Dictionary<string, DestinationConfig>
        {
            ["order-saga"] = new() { Address = orderSagaUrl }
        }
    });
}

builder.Services.AddReverseProxy().LoadFromMemory(routes, clusters);
builder.Services.AddHttpClient("internal", c => c.Timeout = TimeSpan.FromSeconds(120));

var app = builder.Build();

app.MapGet("/health", () => Results.Ok(new
{
    status = "healthy",
    service = "ApiGateway",
    downstream = new
    {
        reservation = reservationUrl,
        orderSaga = string.IsNullOrWhiteSpace(orderSagaUrl) ? "not-configured" : orderSagaUrl,
        payment = string.IsNullOrWhiteSpace(paymentUrl) ? "not-configured" : paymentUrl
    }
}));

// Fallback claro enquanto OrderSagaService (branch John) ainda nao esta conectado ao gateway.
if (string.IsNullOrWhiteSpace(orderSagaUrl))
{
    app.MapPost("/reservas/{reservaId}/pagamento", () =>
        Results.Json(
            new { erro = "OrderSagaService ainda nao configurado no gateway (Services:OrderSagaUrl)." },
            statusCode: StatusCodes.Status503ServiceUnavailable));
}

// Coordenacao das rotas de teste /_teste/* entre os microsservicos
app.MapPost("/_teste/reset", async (HttpContext ctx, IHttpClientFactory httpFactory, CancellationToken ct) =>
{
    var client = httpFactory.CreateClient("internal");
    var res = await ForwardPostAsync(client, $"{reservationUrl.TrimEnd('/')}/_teste/reset", ctx, null, ct);
    if (!res.IsSuccessStatusCode)
        return Results.StatusCode((int)res.StatusCode);

    if (!string.IsNullOrWhiteSpace(orderSagaUrl))
        await TryOptionalPostAsync(client, $"{orderSagaUrl.TrimEnd('/')}/_teste/reset", ctx, null, ct);

    if (!string.IsNullOrWhiteSpace(paymentUrl))
        await TryOptionalPostAsync(client, $"{paymentUrl.TrimEnd('/')}/_teste/reset", ctx, null, ct);

    return Results.Ok(new { ok = true });
});

app.MapPost("/_teste/carga", async (HttpContext ctx, IHttpClientFactory httpFactory, CancellationToken ct) =>
{
    var client = httpFactory.CreateClient("internal");
    using var ms = new MemoryStream();
    await ctx.Request.Body.CopyToAsync(ms, ct);
    var bodyBytes = ms.ToArray();

    var res = await ForwardPostAsync(client, $"{reservationUrl.TrimEnd('/')}/_teste/carga", ctx, bodyBytes, ct);
    if (!res.IsSuccessStatusCode)
    {
        var err = await res.Content.ReadAsStringAsync(ct);
        return Results.Content(err, "application/json", statusCode: (int)res.StatusCode);
    }

    // Propaga o objeto 'config' (ttl_reserva_segundos e atraso_pagamento_ms) para o PaymentService quando ativo.
    if (!string.IsNullOrWhiteSpace(paymentUrl))
    {
        try
        {
            using var doc = JsonDocument.Parse(bodyBytes);
            if (doc.RootElement.TryGetProperty("config", out var cfgEl))
            {
                var cfgBytes = JsonSerializer.SerializeToUtf8Bytes(cfgEl);
                await TryOptionalPostAsync(client, $"{paymentUrl.TrimEnd('/')}/_teste/config", ctx, cfgBytes, ct);
            }
        }
        catch
        {
            // Ignora erro de propagacao opcional quando servico ainda nao existe.
        }
    }

    return Results.Created("/_teste/carga", new { ok = true });
});

app.MapGet("/_teste/vendas", async (string evento_id, HttpContext ctx, IHttpClientFactory httpFactory, CancellationToken ct) =>
{
    var client = httpFactory.CreateClient("internal");
    var resReq = CreateRequest(HttpMethod.Get, $"{reservationUrl.TrimEnd('/')}/_teste/vendas?evento_id={Uri.EscapeDataString(evento_id)}", ctx);
    using var resResp = await client.SendAsync(resReq, ct);
    var resBody = await resResp.Content.ReadAsStringAsync(ct);

    if (!resResp.IsSuccessStatusCode)
        return Results.Content(resBody, "application/json", statusCode: (int)resResp.StatusCode);

    if (string.IsNullOrWhiteSpace(paymentUrl))
        return Results.Content(resBody, "application/json", statusCode: StatusCodes.Status200OK);

    var root = JsonNode.Parse(resBody)?.AsObject() ?? new JsonObject();

    try
    {
        var payReq = CreateRequest(HttpMethod.Get, $"{paymentUrl.TrimEnd('/')}/_teste/pagamentos?evento_id={Uri.EscapeDataString(evento_id)}", ctx);
        using var payResp = await client.SendAsync(payReq, ct);
        if (payResp.IsSuccessStatusCode)
        {
            var payBody = await payResp.Content.ReadAsStringAsync(ct);
            var payNode = JsonNode.Parse(payBody);
            if (payNode is JsonArray arr)
            {
                root["pagamentos_aprovados"] = arr;
            }
            else if (payNode is JsonObject obj && obj["pagamentos_aprovados"] is JsonArray nested)
            {
                root["pagamentos_aprovados"] = nested.DeepClone();
            }
        }
    }
    catch
    {
        // Se PaymentService nao estiver acessivel, mantem lista vazia retornada por ReservationService.
    }

    return Results.Content(root.ToJsonString(), "application/json", statusCode: StatusCodes.Status200OK);
});

app.MapReverseProxy();
app.Run();

static HttpRequestMessage CreateRequest(HttpMethod method, string url, HttpContext ctx)
{
    var req = new HttpRequestMessage(method, url);
    if (ctx.Request.Headers.TryGetValue("X-Chave-Teste", out var testKey))
        req.Headers.TryAddWithoutValidation("X-Chave-Teste", testKey.ToArray());
    return req;
}

static async Task<HttpResponseMessage> ForwardPostAsync(
    HttpClient client,
    string url,
    HttpContext ctx,
    byte[]? body,
    CancellationToken ct)
{
    var req = CreateRequest(HttpMethod.Post, url, ctx);
    if (body is not null)
        req.Content = new ByteArrayContent(body) { Headers = { { "Content-Type", "application/json" } } };

    return await client.SendAsync(req, ct);
}

static async Task TryOptionalPostAsync(
    HttpClient client,
    string url,
    HttpContext ctx,
    byte[]? body,
    CancellationToken ct)
{
    try
    {
        using var _ = await ForwardPostAsync(client, url, ctx, body, ct);
    }
    catch
    {
        // Servicos opcionais ainda nao conectados.
    }
}
