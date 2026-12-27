// Copyright (C) 2026  Kovalyov Georgiy
// This file is part of Method.
//
// Method is free software: you can redistribute it and/or modify it under the
// terms of the GNU General Public License as published by the Free Software
// Foundation, either version 3 of the License, or (at your option) any later
// version. See LICENSE for details.

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Method.Core.Tunnel;

/// <summary>
/// Конфигурация для запуска и перезапуска движка. В аргументах процесса только
/// имя команды и stdin. Свою копию в UTF-8 затираем при завершении сессии.
/// </summary>
public sealed class EngineConfiguration(string json) : IDisposable
{
    private byte[]? _bytes = Encoding.UTF8.GetBytes(json);

    internal ReadOnlyMemory<byte> Bytes =>
        _bytes ?? throw new ObjectDisposedException(nameof(EngineConfiguration));

    public static ProcessStartInfo StartInfo(string enginePath, bool check = false) =>
        new(enginePath, [check ? "check" : "run", "-c", "stdin"])
        {
            RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

    public async Task SendAsync(Process process, CancellationToken ct = default)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            // Отмена WriteAsync для канала на Windows может ждать чтения
            // на другом конце. Ограничиваем снаружи и саму запись, и EOF.
            await WriteAsync(process, Bytes).WaitAsync(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
        }
        catch
        {
            Kill(process);
            throw;
        }
    }

    private static async Task WriteAsync(Process process, ReadOnlyMemory<byte> bytes)
    {
        await using var input = process.StandardInput;
        await input.BaseStream.WriteAsync(bytes).ConfigureAwait(false);
    }

    internal static void Kill(Process process)
    {
        try { process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { /* уже завершился */ }
        catch (System.ComponentModel.Win32Exception) { /* уже завершился или недоступен */ }
    }

    public void Dispose()
    {
        var bytes = Interlocked.Exchange(ref _bytes, null);
        if (bytes is not null) CryptographicOperations.ZeroMemory(bytes);
    }
}
