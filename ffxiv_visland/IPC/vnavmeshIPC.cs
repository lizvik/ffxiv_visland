using Dalamud.Plugin.Services;
using MappingTheRealm.Ipc;
using System;
using System.Collections.Generic;
using System.Numerics;
using visland.Gathering;

namespace visland.IPC;

public class NavmeshIPC : IDisposable {
    public const string Name = "MappingTheRealm";

    private readonly MappingTheRealmIpc _mtr;
    private readonly NavigationController _navigation;
    private readonly SimpleMoveDrain _simpleMoveDrain;
    public bool IsDrainingSimpleMove => _simpleMoveDrain.Active;
    private bool _disposed;
    public string? LastRequestFailure { get; private set; }

    public NavmeshIPC() : this(null) { }

    internal NavmeshIPC(IMovementBackend? movementBackend) {
        _mtr = new(Service.Interface);
        _simpleMoveDrain = new(() => false, () => _mtr.Stop());
        movementBackend ??= new MtrMovementBackend(_mtr);
        _navigation = new(movementBackend, (_, _) => { });
        Service.Framework.Update += Update;
    }

    public bool IsEnabled => _mtr.IsSupported;

    public bool IsReady() => _mtr.IsSupported && _mtr.IsReadySafe;
    public Vector3? QueryMeshNearestPoint(Vector3 pos, float halfExtentXZ, float halfExtentY)
        => _mtr.GetNearestPointOnMesh(pos, halfExtentXZ, halfExtentY);
    public Vector3? QueryMeshPointOnFloor(Vector3 pos, bool allowUnlandable, float halfExtentXZ)
        => _mtr.GetFloor(pos, allowUnlandable, halfExtentXZ);

    public void MoveTo(List<Vector3> waypoints, bool fly) {
        LastRequestFailure = null;
        if (waypoints.Count > 0)
            PathfindAndMoveTo(waypoints[^1], fly);
    }

    public void Stop() {
        _navigation.Stop();
        LastRequestFailure = null;
        _mtr.Stop();
    }

    public bool IsRunning() => _navigation.Following && _mtr.IsPathingSafe && _mtr.IsMovingSafe && !_mtr.IsPathfindingSafe;
    public Vector3? CurrentWaypoint() => null;
    public int? RemainingWaypointCount() => null;

    public bool PathfindAndMoveTo(Vector3 pos, bool allowFlight, float? tolerance = null,
        uint mountId = 0, float mountDistance = 20) {
        if (IsDrainingSimpleMove || _navigation.Busy || !_mtr.IsSupported) return false;
        LastRequestFailure = null;
        return _navigation.Request(pos, tolerance ?? 1.5f, new(mountId, mountDistance, allowFlight));
    }

    public bool MovementTaskBusy => _navigation.Busy;
    public bool PathfindInProgress() => IsDrainingSimpleMove || (_navigation.Busy && !IsRunning());

    private void Update(IFramework framework) {
        _simpleMoveDrain.Update();
        if (IsDrainingSimpleMove) return;
        if (_disposed) {
            Service.Framework.Update -= Update;
            return;
        }
        if (_navigation.Update() is { } failure) {
            LastRequestFailure = failure;
            Service.Log.Warning($"Navigation request failed: {failure}");
        }
    }

    public void Dispose() {
        if (_disposed) return;
        _disposed = true;
        Service.Framework.Update -= Update;
        Stop();
        _navigation.Dispose();
        _simpleMoveDrain.Reset();
    }

    internal void DrainSimpleMove(Func<bool> cleanupCompleted) {
        _simpleMoveDrain.Begin(cleanupCompleted);
    }
}
