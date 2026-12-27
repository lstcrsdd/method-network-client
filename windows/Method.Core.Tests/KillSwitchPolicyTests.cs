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

    [Fact]
    public void Без_записи_отметки_блокировка_не_начинается()
    {
        var blocked = false;
        // Каталог вместо файла воспроизводит отказ даже при запуске от администратора.
        Directory.CreateDirectory(Marker);
        var policy = new KillSwitchPolicy(Marker);
        var error = Record.Exception(() => policy.Enable(() => blocked = true));
        Assert.True(error is IOException or UnauthorizedAccessException);
        Assert.False(blocked);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void Повторная_остановка_после_сбоя_снимает_нашу_блокировку()
    {
        var policy = new KillSwitchPolicy(Marker);
        Assert.True(policy.Enable(() => File.Exists(Marker)));
        Assert.False(policy.Disable(false, () => false));
        Assert.True(File.Exists(Marker));

        var restarted = new KillSwitchPolicy(Marker);
        var restored = false;
        Assert.True(restarted.Disable(false, () => restored = true));
        Assert.True(restored);
        Assert.False(File.Exists(Marker));
    }

    [Fact]
    public void Отказ_повторного_включения_не_стирает_прежнюю_отметку()
    {
        var policy = new KillSwitchPolicy(Marker);
        Assert.False(policy.Enable(() => false));
        Assert.False(File.Exists(Marker));
        Assert.True(policy.Enable(() => true));
        Assert.False(policy.Enable(() => false));
        Assert.True(File.Exists(Marker));
    }

    [Fact]
    public void Без_отметки_только_явный_аварийный_сброс_меняет_политику()
    {
        var policy = new KillSwitchPolicy(Marker);
        var restored = false;
        Assert.True(policy.Disable(false, () => restored = true));
        Assert.False(restored);
        Assert.True(policy.Disable(true, () => restored = true));
        Assert.True(restored);
    }
}
