using System;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Ipc.Exceptions;

using MeshStatus = (uint TerritoryId, bool GroundReady, bool FlightReady, bool JumpsReady, bool IsBuilding, float Progress);

namespace MappingTheRealm.Ipc;

public sealed class MappingTheRealmIpc
{
    private readonly ICallGateSubscriber<bool> isReady;
    private readonly ICallGateSubscriber<MeshStatus> getMeshStatus;
    private readonly ICallGateSubscriber<bool> isMoving;
    private readonly ICallGateSubscriber<bool> isPathfinding;
    private readonly ICallGateSubscriber<bool> getJumpsEnabled;
    private readonly ICallGateSubscriber<Vector3, float, float, Vector3?> getNearestPointOnMesh;
    private readonly ICallGateSubscriber<Vector3, bool, float, Vector3?> getFloor;
    private readonly ICallGateSubscriber<Vector3, Vector3, bool, CancellationToken, Task<Vector3[]>> calculatePath;
    private readonly ICallGateSubscriber<Vector3, bool, Task> moveTo;
    private readonly ICallGateSubscriber<Vector3[], bool, Task> moveAlongPath;
    private readonly ICallGateSubscriber<uint, Vector3, float, bool, MovementOptions?, Task> pathToArea;
    private readonly ICallGateSubscriber<Task> stopAsync;
    private readonly ICallGateSubscriber<object> stop;

    public MappingTheRealmIpc(IDalamudPluginInterface pluginInterface)
    {
        isReady = pluginInterface.GetIpcSubscriber<bool>("MappingTheRealm.IsReady");
        getMeshStatus = pluginInterface.GetIpcSubscriber<MeshStatus>("MappingTheRealm.GetMeshStatus");
        isMoving = pluginInterface.GetIpcSubscriber<bool>("MappingTheRealm.IsMoving");
        isPathfinding = pluginInterface.GetIpcSubscriber<bool>("MappingTheRealm.IsPathfinding");
        getJumpsEnabled = pluginInterface.GetIpcSubscriber<bool>("MappingTheRealm.GetJumpsEnabled");
        getNearestPointOnMesh = pluginInterface.GetIpcSubscriber<Vector3, float, float, Vector3?>("MappingTheRealm.GetNearestPointOnMesh");
        getFloor = pluginInterface.GetIpcSubscriber<Vector3, bool, float, Vector3?>("MappingTheRealm.GetFloor");
        calculatePath = pluginInterface.GetIpcSubscriber<Vector3, Vector3, bool, CancellationToken, Task<Vector3[]>>("MappingTheRealm.CalculatePath");
        moveTo = pluginInterface.GetIpcSubscriber<Vector3, bool, Task>("MappingTheRealm.MoveTo");
        moveAlongPath = pluginInterface.GetIpcSubscriber<Vector3[], bool, Task>("MappingTheRealm.MoveAlongPath");
        pathToArea = pluginInterface.GetIpcSubscriber<uint, Vector3, float, bool, MovementOptions?, Task>("MappingTheRealm.PathToArea");
        stopAsync = pluginInterface.GetIpcSubscriber<Task>("MappingTheRealm.StopAsync");
        stop = pluginInterface.GetIpcSubscriber<object>("MappingTheRealm.Stop");
    }

    public bool IsSupported => isReady.HasFunction && isMoving.HasFunction
        && calculatePath.HasFunction && moveTo.HasFunction && moveAlongPath.HasFunction && stop.HasAction;

    public bool IsReadySafe
    {
        get
        {
            if (!isReady.HasFunction) return false;
            try
            {
                if (!isReady.InvokeFunc())
                    return false;
                if (!getMeshStatus.HasFunction)
                    return true;
                var status = getMeshStatus.InvokeFunc();
                return status.GroundReady || (!status.IsBuilding && (status.FlightReady || status.Progress >= 1f));
            }
            catch (IpcNotReadyError) { return false; }
        }
    }

    public bool IsMovingSafe
    {
        get
        {
            if (!isMoving.HasFunction) return false;
            try { return isMoving.InvokeFunc(); }
            catch (IpcNotReadyError) { return false; }
        }
    }

    public bool IsPathfindingSafe
    {
        get
        {
            if (!isPathfinding.HasFunction) return false;
            try { return isPathfinding.InvokeFunc(); }
            catch (IpcNotReadyError) { return false; }
        }
    }

    public bool GetJumpsEnabledSafe
    {
        get
        {
            if (!getJumpsEnabled.HasFunction) return false;
            try { return getJumpsEnabled.InvokeFunc(); }
            catch (IpcNotReadyError) { return false; }
        }
    }

    public Vector3? GetNearestPointOnMesh(Vector3 pos, float halfExtentXZ, float halfExtentY)
    {
        if (!getNearestPointOnMesh.HasFunction) return null;
        try { return getNearestPointOnMesh.InvokeFunc(pos, halfExtentXZ, halfExtentY); }
        catch (IpcNotReadyError) { return null; }
    }

    public Vector3? GetFloor(Vector3 pos, bool allowUnlandable, float halfExtentXZ)
    {
        if (!getFloor.HasFunction) return null;
        try { return getFloor.InvokeFunc(pos, allowUnlandable, halfExtentXZ); }
        catch (IpcNotReadyError) { return null; }
    }

    public async Task<Vector3[]> CalculatePathAsync(Vector3 from, Vector3 to, bool fly, CancellationToken token)
    {
        if (!calculatePath.HasFunction) return [];
        try { return await calculatePath.InvokeFunc(from, to, fly, token).WaitAsync(token); }
        catch (IpcNotReadyError) { return []; }
    }

    public Task MoveToAsync(Vector3 destination, bool fly, CancellationToken token) =>
        RunRouteAsync(() => moveTo.InvokeFunc(destination, fly), token);

    public Task MoveAlongPathAsync(Vector3[] waypoints, bool fly, CancellationToken token) =>
        RunRouteAsync(() => moveAlongPath.InvokeFunc(waypoints, fly), token);

    public Task PathToAreaAsync(uint territory, Vector3 center, float radius, bool includeHeight, CancellationToken token,
        MovementOptions? movementOptions = null) =>
        RunRouteAsync(() => pathToArea.InvokeFunc(territory, center, radius, includeHeight, movementOptions), token);

    public async Task StopAsync(CancellationToken token = default)
    {
        if (!stopAsync.HasFunction)
        {
            Stop();
            return;
        }
        try { await stopAsync.InvokeFunc().WaitAsync(token); }
        catch (IpcNotReadyError) { }
    }

    private async Task RunRouteAsync(Func<Task> start, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsSupported)
            throw new InvalidOperationException("MappingTheRealm 2.x IPC is unavailable.");
        var route = start();
        using var cancellation = token.Register(Stop);
        await route.WaitAsync(token);
    }

    public void Stop()
    {
        try { stop.InvokeAction(); }
        catch (IpcNotReadyError) { }
    }
}
