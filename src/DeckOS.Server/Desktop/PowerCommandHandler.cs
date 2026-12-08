using System.Diagnostics;
using System.Runtime.InteropServices;
using DeckOS.Core.Commands;

namespace DeckOS.Server.Desktop;

/// <summary>
/// "power." komutları: power.lock | power.sleep | power.monitorOff | power.signOut | power.restart | power.shutdown.
/// Onay tablette sorulur (butonun "Onay iste" ayarı); sunucu gelen komutu hemen uygular.
/// </summary>
public sealed class PowerCommandHandler(ILogger<PowerCommandHandler> logger) : ICommandHandler
{
    public string Prefix => "power.";

    public ValueTask<CommandResult> HandleAsync(CommandRequest request, CancellationToken cancellationToken)
    {
        logger.LogInformation("Güç komutu: {Action}", request.Action);
        try
        {
            switch (request.Action)
            {
                case "power.lock":
                    LockWorkStation();
                    break;
                case "power.sleep":
                    // Yanıt tablete ulaşsın diye bir an sonra.
                    Later(() => SetSuspendState(false, false, false));
                    break;
                case "power.monitorOff":
                    Later(() => SendMessageTimeout(new IntPtr(0xFFFF), 0x0112, new IntPtr(0xF170), new IntPtr(2), 0x0002, 1000, out _));
                    break;
                case "power.signOut":
                    Shutdown("/l");
                    break;
                case "power.restart":
                    Shutdown("/r /t 0");
                    break;
                case "power.shutdown":
                    Shutdown("/s /t 0");
                    break;
                default:
                    return ValueTask.FromResult(CommandResult.Fail("unknown_action", $"Bilinmeyen komut: {request.Action}"));
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return ValueTask.FromResult(CommandResult.Fail("failed", ex.Message));
        }

        return ValueTask.FromResult(CommandResult.Success());
    }

    private static void Later(Action action) => _ = Task.Delay(400).ContinueWith(_ => action(), TaskScheduler.Default);

    private static void Shutdown(string args) => Later(() =>
    {
        using var p = Process.Start(new ProcessStartInfo("shutdown.exe", args) { CreateNoWindow = true, UseShellExecute = false });
    });

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool LockWorkStation();

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
}
