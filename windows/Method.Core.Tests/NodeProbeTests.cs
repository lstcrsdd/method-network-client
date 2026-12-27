// Copyright (C) 2026  Kovalyov Georgiy
// This file is part of Method.
//
// Method is free software: you can redistribute it and/or modify it under the
// terms of the GNU General Public License as published by the Free Software
// Foundation, either version 3 of the License, or (at your option) any later
// version. See LICENSE for details.

using System.Net;
using System.Net.Http.Json;
using Method.Core.Services;
using Xunit;

namespace Method.Core.Tests;

public class NodeProbeTests
{
    [Theory]
    [InlineData(0, 90, 43, 3, 43)]
    [InlineData(0, 98, 0, 3, 98)]
    [InlineData(0, 0, 49, 2, null)]
    [InlineData(52, 0, 0, 3, 52)]
    public async Task Проверка_переживает_один_отказ_и_выбирает_лучший_ответ(
        int first, int second, int third, int calls, int? best)
    {
        using var handler = new Responses(first, second, third);
        using var http = new HttpClient(handler);
        var api = new ClashApiClient(http, "127.0.0.1:18080", "test-token");
        var result = await NodeProbe.MeasureAsync(api, CancellationToken.None);
        Assert.Equal(calls, handler.Requests.Count);
        Assert.All(handler.Requests, request =>
        {
            Assert.Equal("Bearer test-token", request.Authorization);
            Assert.Equal("/proxies/proxy/delay", request.Path);
        });
        Assert.Equal(best.HasValue, result.Reachable);
        Assert.Equal(best, result.Milliseconds);
    }

    [Fact]
    public async Task Отмена_не_запускает_повторный_замер()
    {
        using var cts = new CancellationTokenSource();
        using var handler = new Responses(0, 35, 40) { OnRequest = cts.Cancel };
        using var http = new HttpClient(handler);
        var api = new ClashApiClient(http, "127.0.0.1:18080", "test-token");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NodeProbe.MeasureAsync(api, cts.Token));
        Assert.Single(handler.Requests);
    }

    private sealed class Responses(params int[] delays) : HttpMessageHandler
    {
        public List<(string? Authorization, string Path)> Requests { get; } = [];
        public Action? OnRequest { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request.Headers.Authorization?.ToString(), request.RequestUri!.AbsolutePath));
            OnRequest?.Invoke();
            var delay = delays[Requests.Count - 1];
            return Task.FromResult(delay == 0
                ? new HttpResponseMessage(HttpStatusCode.GatewayTimeout)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { delay }) });
        }
    }
}
