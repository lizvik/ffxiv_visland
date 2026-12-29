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
    private volatile bool _disposed;
    private volatile string? _failure;

    public bool Busy => _task is { IsCompleted: false };
    public string? Failure => Busy ? null : _failure;

    public bool Start(Vector3 target, float tolerance, MovementSettings settings) {
        if (_disposed || Busy || !mtr.IsSupported || !Player.Available || Player.Territory == 0)
            return false;

        _failure = null;
        var cts = new CancellationTokenSource();
        Volatile.Write(ref _cts, cts);

        var territory = Player.Territory;
        var isDiving = Player.IsDiving;
        var options = BuildOptions(settings);
        _task = RunAsync(cts, territory, target, tolerance, isDiving, options);
        return true;
    }

    private async Task RunAsync(CancellationTokenSource cts, uint territory, Vector3 target,
        float tolerance, bool isDiving, MovementOptions options) {
        var token = cts.Token;
        try {
            try {
                await mtr.PathToAsync(territory, target, token, options);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && !token.IsCancellationRequested
                && !isDiving && tolerance > 1.5f) {
                Service.Log.Debug($"MTR PathTo failed ({ex.Message}); retrying with PathToArea (radius={tolerance:F2}).");
                await Service.Framework.RunOnTick(() => {
                    if (_disposed || token.IsCancellationRequested)
                        return Task.CompletedTask;
                    return mtr.PathToAreaAsync(territory, target, tolerance, includeHeight: true, token, options);
                }, cancellationToken: token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) {
            _failure = "mtr-move-failed";
            Service.Log.Warning(ex, "MappingTheRealm movement failed");
        }
        finally {
            Interlocked.CompareExchange(ref _cts, null, cts);
            cts.Dispose();
        }
    }

    private static MovementOptions BuildOptions(MovementSettings settings) {
        var useSpecificMount = settings.MountId != 0 && Player.IsMountUnlocked(settings.MountId);
        return new() {
            StayInZone = true,
            UseMount = true,
            UseMountRoulette = !useSpecificMount,
            MountId = useSpecificMount ? settings.MountId : null,
            UseFlight = settings.AllowFlight,
            UseSprint = true,
            MinMountDistance = (uint)Math.Max(0, MathF.Round(settings.MountDistance)),
            UseAetherytes = false,
            UseAethernet = false,
            UseWarps = false,
            UseChocoboPorter = false,
        };
    }

    public void Cancel() {
        var cts = Volatile.Read(ref _cts);
        if (cts != null) {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        mtr.Stop();
    }

    public void Dispose() {
        if (_disposed) return;
        _disposed = true;
        Cancel();
    }
}
