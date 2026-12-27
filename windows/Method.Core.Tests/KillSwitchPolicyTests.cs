// Copyright (C) 2026  Kovalyov Georgiy
// This file is part of Method.
//
// Method is free software: you can redistribute it and/or modify it under the
// terms of the GNU General Public License as published by the Free Software
// Foundation, either version 3 of the License, or (at your option) any later
// version. See LICENSE for details.

using Method.Core.Tunnel;
using Xunit;

namespace Method.Core.Tests;

public sealed class KillSwitchPolicyTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("method-policy-").FullName;
    private string Marker => Path.Combine(_dir, "killswitch.on");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Без_старой_отметки_профили_не_меняются_даже_при_сбросе(bool force)
    {
        var policy = new KillSwitchPolicy(Marker);
        Assert.True(policy.ClearLegacyMarker(force));
        Assert.False(policy.RecoveryRequired);
    }

    [Fact]
    public void Аварийная_отметка_не_ослабляет_профили_при_перезапуске()
    {
        File.WriteAllText(Marker, DateTimeOffset.UtcNow.ToString("O"));
        var policy = new KillSwitchPolicy(Marker);
        Assert.False(policy.ClearLegacyMarker(false));
        Assert.True(policy.RecoveryRequired);
        Assert.True(policy.ClearLegacyMarker(true));
        Assert.False(policy.RecoveryRequired);
    }
}
