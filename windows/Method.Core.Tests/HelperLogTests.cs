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

/// <summary>
/// Журнал привилегированной части не должен становиться хроникой того, чем
/// человек пользуется. Проверяем именно это: файл уходит в чужие руки при первом
/// же разборе неполадки, и полный путь к программе там — уже утечка.
/// </summary>
public class HelperLogTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"method-helper-{Guid.NewGuid():N}.log");

    public void Dispose()
    {
        try { File.Delete(_path); } catch (IOException) { /* не критично */ }
        GC.SuppressFinalize(this);
    }

    [Theory]
    [InlineData(@"INFO router: found process path: C:\Users\Иван Иванов\Каталог\Some App.exe")]
    [InlineData(@"копирование C:\Program Files\Method\sing-box.exe в D:\врем\sing-box.exe")]
    [InlineData("outbound/hysteria2[proxy]: outbound connection to 192.0.2.1:443")]
    [InlineData("INFO dns: exchanged sensitive.example AAAA 2001:db8::1")]
    public void События_приложений_и_соединений_не_пишутся(string line)
    {
        var log = new HelperLog(_path);
        log.WriteEngine(line);
        Assert.False(File.Exists(_path));
    }

    [Theory]
    [InlineData("FATAL adapter already exists: 192.0.2.1", HelperLog.AdapterConflict)]
    [InlineData("ERROR DNS timeout: sensitive.example [2001:db8::1]", "превышено время ожидания")]
    [InlineData(@"WARN permission denied C:\Users\User Name\Secret App.exe", "отказано в доступе")]
    [InlineData("ERROR https://panel.example/sub?token=test-only", "подробности скрыты для защиты данных")]
    [InlineData("FATAL unknown key: synthetic-secret\ninjected", "подробности скрыты для защиты данных")]
    public void Вместо_вывода_ядра_остаётся_только_причина(string line, string reason)
    {
        var log = new HelperLog(_path);
        log.WriteEngine(line);
        Assert.Equal(reason, HelperLog.EngineDiagnostic(line));
        Assert.EndsWith("движок| " + reason, Assert.Single(File.ReadAllLines(_path)), StringComparison.Ordinal);
    }

    [Fact]
    public void Наши_записи_не_чистятся()
    {
        // Свои строки мы пишем сами и путей в них не кладём; трогать их незачем,
        // а путь к конфигурации в сообщении об ошибке — как раз то, что нужно
        // видеть при разборе.
        var log = new HelperLog(_path);

        log.Write(@"конфигурация записана: C:\ProgramData\Method\config.json");

        Assert.Contains(@"C:\ProgramData\Method\config.json", File.ReadAllText(_path), StringComparison.Ordinal);
    }
}
