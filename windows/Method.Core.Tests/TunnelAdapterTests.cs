// Copyright (C) 2026  Kovalyov Georgiy
// This file is part of Method.
//
// Method is free software: you can redistribute it and/or modify it under the
// terms of the GNU General Public License as published by the Free Software
// Foundation, either version 3 of the License, or (at your option) any later
// version. See LICENSE for details.

using System.Net;
using System.Runtime.Versioning;
using System.Text.Json;
using Method.Core.Core;
using Method.Core.Tunnel;
using Xunit;

namespace Method.Core.Tests;

// Методы сравнения не обращаются к ОС. Проверяем контракт с Windows также на других сборочных машинах.
[SupportedOSPlatform("windows")]
public sealed class TunnelAdapterTests
{
    [Fact]
    public void Адаптер_из_собранной_конфигурации_распознаётся_защитой()
    {
        var config = SingBoxConfigBuilder.BuildJson(TestProfiles.Hysteria2(),
            new SingBoxConfigBuilder.Options { ClashSecret = "test" });
        using var doc = JsonDocument.Parse(config);
        var tun = doc.RootElement.GetProperty("inbounds").EnumerateArray()
            .Single(item => item.GetProperty("type").GetString() == "tun");
        var name = tun.GetProperty("interface_name").GetString()!;
        var cidr = tun.GetProperty("address")[0].GetString()!.Split('/');
        Assert.True(TunLifecycle.IsTunnelAdapter(name, "sing-tun Tunnel",
            IPAddress.Parse(cidr[0]), int.Parse(cidr[1])));
    }

    [Theory]
    [InlineData("Method 2", "sing-tun Tunnel #2", "198.18.2.1", 30, true)]
    [InlineData("METHOD 11", "Wintun Userspace Tunnel #12", "198.18.2.1", 30, true)]
    [InlineData("Method", "Ethernet", "198.18.2.1", 30, false)]
    [InlineData("Other", "sing-tun Tunnel", "198.18.2.1", 30, false)]
    [InlineData("Method 2a", "sing-tun Tunnel", "198.18.2.1", 30, false)]
    [InlineData("Method ", "sing-tun Tunnel", "198.18.2.1", 30, false)]
    [InlineData("Method", "sing-tun Tunnel #", "198.18.2.1", 30, false)]
    [InlineData("Method", "sing-tun Tunnel", "198.18.2.2", 30, false)]
    [InlineData("Method", "sing-tun Tunnel", "198.18.2.1", 24, false)]
    [InlineData("Method", "sing-tun Tunnel", "2001:db8::1", 30, false)]
    public void Повторно_созданный_интерфейс_отличается_от_постороннего(
        string name, string description, string address, int prefix, bool expected)
    {
        Assert.Equal(expected, TunLifecycle.IsTunnelAdapter(name, description, IPAddress.Parse(address), prefix));
    }
}
