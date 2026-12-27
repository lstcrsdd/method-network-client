// Copyright (C) 2026  Kovalyov Georgiy
// This file is part of Method.
//
// Method is free software: you can redistribute it and/or modify it under the
// terms of the GNU General Public License as published by the Free Software
// Foundation, either version 3 of the License, or (at your option) any later
// version. See LICENSE for details.

using System.Diagnostics;
using System.Text;
using Method.Core.Tunnel;
using Xunit;

namespace Method.Core.Tests;

public sealed class EngineConfigurationTests
{
    [Theory]
    [InlineData(true, "check")]
    [InlineData(false, "run")]
    public void Команда_получает_только_stdin(bool check, string command)
    {
        var info = EngineConfiguration.StartInfo("sing-box", check);
        Assert.Equal(new[] { command, "-c", "stdin" }, info.ArgumentList);
        Assert.True(info.RedirectStandardInput);
        Assert.False(info.UseShellExecute);
    }

    [Fact]
    public void Остановка_затирает_буфер_повторного_запуска()
    {
        const string json = """{"secret":"тестовый ключ"}""";
        var config = new EngineConfiguration(json);
        var buffer = config.Bytes;
        Assert.Equal(json, Encoding.UTF8.GetString(buffer.Span));
        config.Dispose();
        Assert.Equal(new byte[buffer.Length], buffer.ToArray());
        Assert.Throws<ObjectDisposedException>(() => config.Bytes);
    }

    [Fact]
    public async Task Проверка_не_возвращает_фрагменты_конфигурации_при_отказе()
    {
        var result = await EngineValidator.ValidateAsync(
            """{"outbounds":[{"type":"SYNTHETIC_TOKEN"}]}""", EngineLocator.Path);
        Assert.False(result.Ok);
        Assert.DoesNotContain("SYNTHETIC_TOKEN", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Отмена_передачи_завершает_ожидающий_процесс()
    {
        using var config = new EngineConfiguration("{}");
        using var process = Process.Start(EngineConfiguration.StartInfo(EngineLocator.Path, check: true))!;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            config.SendAsync(process, new CancellationToken(canceled: true)));
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(process.HasExited);
    }

    [Fact]
    public async Task Не_читающий_канал_процесс_прерывается_по_таймауту()
    {
        // Локальный процесс ждёт без чтения stdin. Никаких сетевых команд.
        var info = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", "Start-Sleep -Seconds 30"])
            : new ProcessStartInfo("/bin/sleep", ["30"]);
        info.RedirectStandardInput = true;
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        using var process = Process.Start(info)!;
        using var config = new EngineConfiguration(new string(' ', 1024 * 1024));
        try
        {
            await Assert.ThrowsAsync<TimeoutException>(() => config.SendAsync(process));
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(process.HasExited);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }
}
