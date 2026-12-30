using MappingTheRealm.Ipc;
using System;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using visland.Helpers;

namespace visland.Gathering;

internal sealed class MtrMovementBackend(MappingTheRealmIpc mtr) : IMovementBackend {
    private static readonly float[] LandingRadii = [2f, 3f, 1f];
    private static readonly float[] LandingTurns = [0f, 0.5f, 0.25f, 0.75f, 0.125f, 0.625f, 0.875f, 0.375f];

    private CancellationTokenSource? _cts;
    private Task? _task;
    private volatile bool _disposed;
    private volatile bool _dispatched;
    private volatile string? _failure;

    public bool Busy => _task is { IsCompleted: false };
    public bool Dispatched => Busy && _dispatched;
    public string? Failure => Busy ? null : _failure;

    public bool Start(Vector3 target, float tolerance, MovementSettings settings) {
        if (_disposed || Busy || !mtr.IsSupported || !Player.Available || Player.Territory == 0)
            return false;

        _failure = null;
        _dispatched = false;
        var cts = new CancellationTokenSource();
        Volatile.Write(ref _cts, cts);

        var territory = Player.Territory;
        var origin = Player.Position;
        var isDiving = Player.IsDiving;
        var wasFlying = Player.ExclusiveFlying;
        var wasMounted = Player.Mounted;
        var needsStop = mtr.IsMovingSafe || mtr.IsPathfindingSafe;
        var jumpsEnabled = mtr.GetJumpsEnabledSafe;
        var useSpecificMount = settings.MountId != 0 && Player.IsMountUnlocked(settings.MountId);
        var distance = Vector3.Distance(origin, target);
        var shouldMount = distance >= settings.MountDistance;

        var groundOrigin = origin;
        var groundTarget = target;
        if (!isDiving && !wasFlying) {
            // Snap off gathering node collision holes so MTR does not spend ~5s in Ground rescue.
            groundOrigin = mtr.GetNearestPointOnMesh(origin, 2f, 2f) ?? origin;
            groundTarget = mtr.GetNearestPointOnMesh(target, Math.Clamp(tolerance, 1.5f, 3f), 2f) ?? target;
        }

        _task = RunAsync(cts, territory, origin, target, groundOrigin, groundTarget, tolerance,
            isDiving, wasFlying, wasMounted, needsStop, jumpsEnabled, shouldMount, useSpecificMount, settings);
        return true;
    }

    private async Task RunAsync(CancellationTokenSource cts, uint territory, Vector3 origin, Vector3 target,
        Vector3 groundOrigin, Vector3 groundTarget, float tolerance, bool isDiving, bool wasFlying, bool wasMounted,
        bool needsStop, bool jumpsEnabled, bool shouldMount, bool useSpecificMount, MovementSettings settings) {
        var token = cts.Token;
        try {
            if (needsStop) {
                await mtr.StopAsync(token);
                if (_disposed || token.IsCancellationRequested)
                    return;
            }

            // Short ground move with jumps enabled: let MTR MoveTo run directly on the snapped mesh target (~0.03ms)
            // so WalkJump/StandingJump transfers execute properly.
            if (!isDiving && !wasFlying && (!shouldMount || !settings.AllowFlight) && jumpsEnabled) {
                if (shouldMount && !wasMounted) {
                    await EnsureMountedAsync(useSpecificMount ? settings.MountId : 0, token);
                    if (_disposed || token.IsCancellationRequested)
                        return;
                }
                await DispatchMoveToWithFallbackAsync(territory, target, groundTarget, tolerance, isDiving,
                    shouldMount || wasMounted, useSpecificMount, fly: false, settings, token);
                return;
            }

            Vector3[] path;
            bool fly;
            if (isDiving || (settings.AllowFlight && wasFlying)) {
                fly = true;
                path = await PathfindNearAsync(origin, target, fly: true, allowLandingProbe: !isDiving, token);
            }
            else if (!shouldMount || !settings.AllowFlight) {
                fly = false;
                path = await CalculatePathOnTickAsync(groundOrigin, groundTarget, fly: false, token);
            }
            else {
                // Long-distance move from ground with flight allowed: compute both once and reuse the winner directly.
                var (ground, flight) = await CalculateBothOnTickAsync(groundOrigin, groundTarget, origin, target, token);
                fly = flight.Length > 0 && (ground.Length == 0 || PreferFlight(groundOrigin, ground, origin, flight));
                path = fly ? flight : ground;
                if (path.Length == 0) {
                    fly = true;
                    path = await PathfindNearAsync(origin, target, fly: true, allowLandingProbe: true, token);
                }
            }

            if (_disposed || token.IsCancellationRequested)
                return;

            if (path.Length == 0) {
                if (!isDiving && tolerance > 1.5f) {
                    var fallbackOptions = BuildOptions(settings, shouldMount || wasMounted, useSpecificMount, fly);
                    await Service.Framework.RunOnTick(() => {
                        if (_disposed || token.IsCancellationRequested)
                            return Task.CompletedTask;
                        _dispatched = true;
                        return mtr.PathToAreaAsync(territory, target, tolerance, includeHeight: true, token, fallbackOptions);
                    }, cancellationToken: token);
                    return;
                }
                _failure = "mtr-path-empty";
                return;
            }

            if ((shouldMount || (fly && !isDiving)) && !wasMounted) {
                var mounted = await EnsureMountedAsync(useSpecificMount ? settings.MountId : 0, token);
                if (_disposed || token.IsCancellationRequested)
                    return;
                if (!mounted && fly && !isDiving) {
                    // Cannot mount (e.g. restricted area): fall back to ground path on foot.
                    fly = false;
                    if (jumpsEnabled) {
                        await DispatchMoveToWithFallbackAsync(territory, target, groundTarget, tolerance, isDiving,
                            useMount: false, useSpecificMount, fly: false, settings, token);
                        return;
                    }
                    path = await CalculatePathOnTickAsync(groundOrigin, groundTarget, fly: false, token);
                    if (path.Length == 0) {
                        _failure = "mtr-mount-failed";
                        return;
                    }
                }
            }

            if (!fly && jumpsEnabled) {
                await DispatchMoveToWithFallbackAsync(territory, target, groundTarget, tolerance, isDiving,
                    shouldMount || wasMounted, useSpecificMount, fly: false, settings, token);
                return;
            }

            await Service.Framework.RunOnTick(() => {
                if (_disposed || token.IsCancellationRequested || !Player.Available)
                    return Task.CompletedTask;
                var waypoints = PrepareWaypoints(path, Player.Position);
                if (waypoints.Length == 0)
                    return Task.CompletedTask;
                _dispatched = true;
                return mtr.MoveAlongPathAsync(waypoints, fly, token);
            }, cancellationToken: token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) {
            _failure = "mtr-move-failed";
            Service.Log.Warning(ex, "MappingTheRealm movement failed");
        }
        finally {
            _dispatched = false;
            Interlocked.CompareExchange(ref _cts, null, cts);
            cts.Dispose();
        }
    }

    private async Task DispatchMoveToWithFallbackAsync(uint territory, Vector3 rawTarget, Vector3 moveTarget,
        float tolerance, bool isDiving, bool useMount, bool useSpecificMount, bool fly,
        MovementSettings settings, CancellationToken token) {
        try {
            await Service.Framework.RunOnTick(() => {
                if (_disposed || token.IsCancellationRequested)
                    return Task.CompletedTask;
                _dispatched = true;
                return mtr.MoveToAsync(moveTarget, fly, token);
            }, cancellationToken: token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !token.IsCancellationRequested
            && !isDiving && tolerance > 1.5f) {
            Service.Log.Debug($"MTR MoveTo failed ({ex.Message}); retrying with PathToArea (radius={tolerance:F2}).");
            var fallbackOptions = BuildOptions(settings, useMount, useSpecificMount, fly);
            await Service.Framework.RunOnTick(() => {
                if (_disposed || token.IsCancellationRequested)
                    return Task.CompletedTask;
                _dispatched = true;
                return mtr.PathToAreaAsync(territory, rawTarget, tolerance, includeHeight: true, token, fallbackOptions);
            }, cancellationToken: token);
        }
    }

    private Task<Vector3[]> CalculatePathOnTickAsync(Vector3 origin, Vector3 target, bool fly, CancellationToken token)
        => Service.Framework.RunOnTick(() => mtr.CalculatePathAsync(origin, target, fly, token), cancellationToken: token);

    private async Task<(Vector3[] Ground, Vector3[] Flight)> CalculateBothOnTickAsync(
        Vector3 groundOrigin, Vector3 groundTarget, Vector3 flightOrigin, Vector3 flightTarget, CancellationToken token) {
        var (groundTask, flightTask) = await Service.Framework.RunOnTick(() => (
            mtr.CalculatePathAsync(groundOrigin, groundTarget, false, token),
            mtr.CalculatePathAsync(flightOrigin, flightTarget, true, token)
        ), cancellationToken: token);
        var ground = await SafePathResultAsync(groundTask, "ground", token);
        var flight = await SafePathResultAsync(flightTask, "flight", token);
        return (ground, flight);
    }

    private static async Task<Vector3[]> SafePathResultAsync(Task<Vector3[]> task, string mode, CancellationToken token) {
        try { return await task; }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) {
            Service.Log.Debug($"MTR {mode} path calculation failed: {ex.Message}");
            return [];
        }
    }

    private async Task<Vector3[]> PathfindNearAsync(Vector3 origin, Vector3 target, bool fly, bool allowLandingProbe, CancellationToken token) {
        var path = await CalculatePathOnTickAsync(origin, target, fly, token);
        if (path.Length > 0 || !fly || !allowLandingProbe)
            return path;

        var deadline = Environment.TickCount64 + 4000;
        var heading = MathF.Atan2(origin.Z - target.Z, origin.X - target.X);
        foreach (var radius in LandingRadii) {
            foreach (var turn in LandingTurns) {
                if (_disposed || token.IsCancellationRequested || Environment.TickCount64 >= deadline)
                    return [];
                var (sin, cos) = MathF.SinCos(heading + turn * MathF.Tau);
                var probe = target + new Vector3(cos * radius, 2f, sin * radius);
                var floor = await Service.Framework.RunOnTick(() => mtr.GetFloor(probe, true, 0.25f), cancellationToken: token);
                if (floor is not { } landing
                    || Vector2.Distance(new(landing.X, landing.Z), new(target.X, target.Z)) > 3f
                    || MathF.Abs(landing.Y - target.Y) > 2.5f)
                    continue;
                using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                attemptCts.CancelAfter(1000);
                try {
                    path = await CalculatePathOnTickAsync(origin, landing, fly: true, attemptCts.Token);
                    if (path.Length > 0)
                        return path;
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            }
        }
        return [];
    }

    private async Task<bool> EnsureMountedAsync(uint mountId, CancellationToken token) {
        var deadline = Environment.TickCount64 + 5000;
        var nextAttemptAt = 0L;
        while (!_disposed && !token.IsCancellationRequested && Environment.TickCount64 < deadline) {
            var mounted = await Service.Framework.RunOnTick(() => {
                if (!Player.Available) return false;
                if (Player.Mounted) return true;
                var now = Environment.TickCount64;
                if (now >= nextAttemptAt && !Player.IsCasting && !Player.Mounting && !Player.IsJumping
                    && Player.AnimationLock <= 0) {
                    Player.Mount(mountId);
                    nextAttemptAt = now + 500;
                }
                return false;
            }, cancellationToken: token);
            if (mounted) return true;
            await Task.Delay(50, token);
        }
        return await Service.Framework.RunOnTick(() => Player.Available && Player.Mounted, cancellationToken: token);
    }

    private static Vector3[] PrepareWaypoints(Vector3[] path, Vector3 playerPosition) {
        if (path.Length <= 1)
            return path.Length == 1 ? [playerPosition, path[0]] : path;

        // Only drop already-passed leading points within 3 yalms along the local segment direction,
        // so cave exits and U-turns away from the final target are never pruned.
        var skip = 0;
        while (skip < path.Length - 1) {
            var curr = path[skip];
            var next = path[skip + 1];
            var toCurr = curr - playerPosition;
            if (toCurr.LengthSquared() > 9f)
                break;
            var seg = next - curr;
            if (seg.LengthSquared() < 0.01f || Vector3.Dot(toCurr, seg) <= 0f)
                ++skip;
            else
                break;
        }
        if (skip == 0)
            return path;
        return path.Length - skip == 1 ? [playerPosition, path[skip]] : path[skip..];
    }

    private static bool PreferFlight(Vector3 groundOrigin, Vector3[] ground, Vector3 flightOrigin, Vector3[] flight) {
        var groundLen = PathLength(groundOrigin, ground);
        var flightLen = PathLength(flightOrigin, flight);
        // When we are already mounting with flight enabled, prefer flying unless it requires a large detour (e.g. caves).
        return flightLen <= groundLen * 1.2f;
    }

    private static float PathLength(Vector3 origin, Vector3[] points) {
        var total = 0f;
        var prev = origin;
        foreach (var p in points) {
            total += Vector3.Distance(prev, p);
            prev = p;
        }
        return total;
    }

    private static MovementOptions BuildOptions(MovementSettings settings, bool useMount, bool useSpecificMount, bool fly) => new() {
        StayInZone = true,
        UseMount = useMount,
        UseMountRoulette = !useSpecificMount,
        MountId = useSpecificMount ? settings.MountId : null,
        UseFlight = fly,
        UseSprint = true,
        MinMountDistance = (uint)Math.Max(0, MathF.Round(settings.MountDistance)),
        UseAetherytes = false,
        UseAethernet = false,
        UseWarps = false,
        UseChocoboPorter = false,
    };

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
