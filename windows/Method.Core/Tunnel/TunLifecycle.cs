// Copyright (C) 2026  Kovalyov Georgiy
// This file is part of Method.
//
// Method is free software: you can redistribute it and/or modify it under the
// terms of the GNU General Public License as published by the Free Software
// Foundation, either version 3 of the License, or (at your option) any later
// version. See LICENSE for details.

using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.Versioning;

namespace Method.Core.Tunnel;

/// <summary>
/// Уборка перед запуском движка и после остановки.
///
/// Без неё следующее подключение натыкается на обломки прошлого: «set ipv4
/// address: the object already exists», подвисание на десятки секунд и
/// «таймаут подключения» на ровном месте.
///
/// <para><b>Главное правило: трогаем только своё.</b> На машине человека
/// параллельно живут другие клиенты на том же драйвере. Погасить чужой процесс
/// или отключить чужой адаптер — значит оборвать чужой туннель, и выглядеть это
/// будет как поломка того клиента, а не нашего.</para>
/// </summary>
[SupportedOSPlatform("windows")]
public static class TunLifecycle
{
    /// <summary>
    /// Базовое имя адаптера. Для идентификации сверяем ещё описание и адрес.
    /// </summary>
    public const string InterfaceName = AppPaths.ProductName;

    /// <summary>Windows может добавить номер к имени и описанию повторно созданного адаптера.</summary>
    public static bool IsTunnelAdapter(string name, string description, System.Net.IPAddress address, int prefix)
    {
        static bool Matches(string value, string expected, string separator) =>
            value.Equals(expected, StringComparison.OrdinalIgnoreCase) ||
            (value.StartsWith(expected + separator, StringComparison.OrdinalIgnoreCase) &&
             value.Length > expected.Length + separator.Length &&
             value[(expected.Length + separator.Length)..].All(char.IsAsciiDigit));

        return Matches(name, InterfaceName, " ") &&
               (Matches(description, "sing-tun Tunnel", " #") || Matches(description, "Wintun Userspace Tunnel", " #")) &&
               prefix == 30 && address.ToString() == "198.18.2.1";
    }

    /// <summary>Вызывать перед каждым запуском и переподключением.</summary>
    public static async Task PrepareForStartAsync(Action<string>? log = null, CancellationToken ct = default)
    {
        KillOrphanEngine(log);
        // Windows освобождает LUID и адрес не мгновенно; без пауз следующий старт
        // видит адаптер ещё занятым.
        await Task.Delay(800, ct).ConfigureAwait(false);
        await CleanUpStaleAdaptersAsync(log, ct).ConfigureAwait(false);
        await Task.Delay(700, ct).ConfigureAwait(false);
    }

    /// <summary>После остановки — дать драйверу освободить адрес.</summary>
    public static async Task AfterStopAsync(Action<string>? log = null, CancellationToken ct = default)
    {
        KillOrphanEngine(log);
        await Task.Delay(500, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Гасит только наш движок — по совпадению пути исполняемого файла. Гасить
    /// по имени процесса нельзя: на машине бывает запущен sing-box другого
    /// клиента, и его туннель оборвётся вместе с нашим.
    /// </summary>
    public static void KillOrphanEngine(Action<string>? log = null)
    {
        string ours;
        try
        {
            ours = Path.GetFullPath(AppPaths.EngineFile);
        }
        catch (Exception e)
        {
            log?.Invoke($"Уборка: путь к движку не разобрать ({e.GetType().Name})");
            return;
        }

        foreach (var process in Process.GetProcessesByName("sing-box"))
        {
            try
            {
                string? path = null;
                try
                {
                    path = process.MainModule?.FileName;
                }
                catch
                {
                    // К модулю чужого процесса доступа может не быть — значит он не наш.
                }

                var isOurs = path is not null
                             && string.Equals(Path.GetFullPath(path), ours, StringComparison.OrdinalIgnoreCase);

                if (isOurs && !process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    log?.Invoke($"Уборка: погашен осиротевший движок (pid {process.Id})");
                }
            }
            catch (Exception e)
            {
                log?.Invoke($"Уборка: процесс {process.Id} не осмотреть ({e.GetType().Name})");
            }
            finally
            {
                process.Dispose();
            }
        }
    }

    /// <summary>
    /// После остановки нашего процесса остаться мог только его прежний адаптер.
    /// Не удаляем чужие Wintun по общему описанию или статусу устройства.
    /// В обычном случае запуск PowerShell не нужен.
    /// </summary>
    private static async Task CleanUpStaleAdaptersAsync(Action<string>? log, CancellationToken ct)
    {
        try
        {
            var stale = NetworkInterface.GetAllNetworkInterfaces().Where(adapter =>
                adapter.OperationalStatus == OperationalStatus.Up &&
                adapter.GetIPProperties().UnicastAddresses.Any(ip =>
                    IsTunnelAdapter(adapter.Name, adapter.Description, ip.Address, ip.PrefixLength))).ToArray();
            if (stale.Length != 1 || !Guid.TryParse(stale[0].Id, out var guid)) return;

            // Если между проверкой и запуском команда встретит уже другой
            // интерфейс с прежним именем, GUID не совпадёт.
            var script = "Get-NetAdapter -IncludeHidden -ErrorAction SilentlyContinue | " +
                         $"Where-Object {{ $_.InterfaceGuid -eq [guid]'{guid:D}' }} | " +
                         "Disable-NetAdapter -Confirm:$false -ErrorAction Stop";
            await RunHiddenAsync("powershell.exe", $"-NoProfile -NonInteractive -Command \"{script}\"", log, ct)
                .ConfigureAwait(false);
        }
        catch (NetworkInformationException e)
        {
            log?.Invoke($"Уборка: адаптер не удалось проверить (код {e.ErrorCode})");
        }
    }

    private static async Task RunHiddenAsync(string file, string arguments, Action<string>? log, CancellationToken ct)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(file, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });

            if (process is null)
            {
                log?.Invoke($"Уборка: {file} не запустился");
                return;
            }

            // Вывод вычитывается до ожидания: переполнение буфера иначе подвешивает
            // дочерний процесс, а вместе с ним и того, кто его ждёт.
            var stdout = process.StandardOutput.ReadToEndAsync(ct);
            var stderr = process.StandardError.ReadToEndAsync(ct);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));

            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Не уложился — обязательно гасим. Брошенный на произвол скрипт
                // продолжает работать и отключает адаптер уже после того, как новый
                // туннель поднялся. Симптом — «подключено, трафика нет» без единой
                // ошибки в журнале.
                log?.Invoke($"Уборка: {file} не уложился в 8 с, гашу");
                try { process.Kill(entireProcessTree: true); } catch { /* уже умер */ }
            }
        }
        catch (Exception e)
        {
            log?.Invoke($"Уборка: {file} не отработал ({e.GetType().Name}: {e.Message})");
        }
    }
}
