// Copyright (C) 2026  Kovalyov Georgiy
// This file is part of Method.
//
// Method is free software: you can redistribute it and/or modify it under the
// terms of the GNU General Public License as published by the Free Software
// Foundation, either version 3 of the License, or (at your option) any later
// version. See LICENSE for details.

using System.Diagnostics;

namespace Method.Core.Tunnel;

/// <summary>
/// Проверка собранной конфигурации через <c>sing-box check</c> перед запуском.
///
/// Проверка необходимая, но не достаточная: <c>check</c> ловит битый JSON,
/// неизвестный тип outbound и неполный outbound, но пропускает, например,
/// незнакомое значение стека TUN — оно падает уже в рантайме. Поэтому запуск
/// после успешной проверки всё равно подтверждается тем, что процесс прожил
/// первые секунды.
/// </summary>
public static class EngineValidator
{
    public sealed record Result(bool Ok, string? Output)
    {
        public string? Error => Ok ? null : Output;
    }

    public static async Task<Result> ValidateAsync(
        string configJson,
        string? enginePath = null,
        CancellationToken ct = default)
    {
        enginePath ??= AppPaths.ResolveEngine();
        if (!File.Exists(enginePath))
            return new Result(false, $"движок не найден: {enginePath}");

        ct.ThrowIfCancellationRequested();
        using var config = new EngineConfiguration(configJson);
        using var process = new Process { StartInfo = EngineConfiguration.StartInfo(enginePath, check: true) };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        try
        {
            if (!process.Start()) return new Result(false, "запустить проверку не удалось");

            // В сообщении парсера бывает фрагмент исходной конфигурации.
            // Отводим оба потока сразу, не сохраняя их в памяти и в журнале.
            var stdout = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            await config.SendAsync(process, timeout.Token).ConfigureAwait(false);
            await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(timeout.Token))
                .WaitAsync(timeout.Token).ConfigureAwait(false);

            return process.ExitCode == 0
                ? new Result(true, null)
                : new Result(false, $"движок отклонил конфигурацию (код {process.ExitCode})");
        }
        catch (OperationCanceledException)
        {
            EngineConfiguration.Kill(process);
            ct.ThrowIfCancellationRequested();
            return new Result(false, "проверка не ответила за 10 с");
        }
        catch (TimeoutException)
        {
            // SendAsync уже остановил процесс, не принявший данные.
            return new Result(false, "движок не принял конфигурацию за 3 с");
        }
        catch (Exception e)
        {
            EngineConfiguration.Kill(process);
            return new Result(false, $"проверить конфигурацию не удалось ({e.GetType().Name})");
        }
    }
}
