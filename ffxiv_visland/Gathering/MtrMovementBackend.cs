using MappingTheRealm.Ipc;
using System;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using visland.Helpers;

namespace visland.Gathering;

internal sealed class MtrMovementBackend(MappingTheRealmIpc mtr) : IMovementBackend {
    private CancellationTokenSource? _cts;
    private Task? _task;
    private bool _disposed;
    private string? _failure;

    public bool Busy => _task is { IsCompleted: false };
    public string? Failure => Busy ? null : _failure;

    public bool Start(Vector3 target, float tolerance, MovementSettings settings) {
        if (_disposed || Busy || !mtr.IsSupported || !Player.Available || Player.Territory == 0)
            return false;

        _failure = null;
        _cts?.Dispose();
        var cts = new CancellationTokenSource();
        _cts = cts;

        var territory = Player.Territory;
        var options = BuildOptions(settings);
        _task = RunAsync(territory, target, tolerance, options, cts.Token);
        return true;
    }

    private async Task RunAsync(uint territory, Vector3 target, float tolerance, MovementOptions options, CancellationToken token) {
        try {
            try {
                await mtr.PathToAsync(territory, target, token, options);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && !token.IsCancellationRequested
                && !Player.IsDiving && tolerance > 1.5f) {
                Service.Log.Debug($"MTR PathTo failed ({ex.Message}); retrying with PathToArea (radius={tolerance:F2}).");
                await mtr.PathToAreaAsync(territory, target, tolerance, includeHeight: true, token, options);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) {
            _failure = "mtr-move-failed";
            Service.Log.Warning(ex, "MappingTheRealm movement failed");
        }
    }

    private static MovementOptions BuildOptions(MovementSettings settings) => new() {
        UseMount = true,
        UseMountRoulette = settings.MountId == 0,
        MountId = settings.MountId != 0 ? settings.MountId : null,
        UseFlight = settings.AllowFlight,
        UseSprint = true,
        MinMountDistance = (uint)Math.Max(0, MathF.Round(settings.MountDistance)),
        UseAetherytes = false,
        UseAethernet = false,
        UseWarps = false,
        UseChocoboPorter = false,
    };

    public void Cancel() {
        if (_cts != null) {
            try { _cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        mtr.Stop();
    }

    public void Dispose() {
        if (_disposed) return;
        _disposed = true;
        Cancel();
        _cts?.Dispose();
        _cts = null;
    }
}
