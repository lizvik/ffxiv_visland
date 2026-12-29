using System;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Ipc.Exceptions;

namespace MappingTheRealm.Ipc;

public sealed class MappingTheRealmIpc
{
    private readonly ICallGateSubscriber<bool> isReady;
    private readonly ICallGateSubscriber<bool> isPathingForCaller;
    private readonly ICallGateSubscriber<bool> isMoving;
    private readonly ICallGateSubscriber<bool> isPathfinding;
    private readonly ICallGateSubscriber<Vector3, float, float, Vector3?> getNearestPointOnMesh;
    private readonly ICallGateSubscriber<Vector3, bool, float, Vector3?> getFloor;
    private readonly ICallGateSubscriber<uint, Vector3, MovementOptions?, Task> pathTo;
    private readonly ICallGateSubscriber<uint, Vector3, float, bool, MovementOptions?, Task> pathToArea;
    private readonly ICallGateSubscriber<object> stop;

    public MappingTheRealmIpc(IDalamudPluginInterface pluginInterface)
    {
        isReady = pluginInterface.GetIpcSubscriber<bool>("MappingTheRealm.IsReady");
        isPathingForCaller = pluginInterface.GetIpcSubscriber<bool>("MappingTheRealm.IsPathingForCaller");
        isMoving = pluginInterface.GetIpcSubscriber<bool>("MappingTheRealm.IsMoving");
        isPathfinding = pluginInterface.GetIpcSubscriber<bool>("MappingTheRealm.IsPathfinding");
        getNearestPointOnMesh = pluginInterface.GetIpcSubscriber<Vector3, float, float, Vector3?>("MappingTheRealm.GetNearestPointOnMesh");
        getFloor = pluginInterface.GetIpcSubscriber<Vector3, bool, float, Vector3?>("MappingTheRealm.GetFloor");
        pathTo = pluginInterface.GetIpcSubscriber<uint, Vector3, MovementOptions?, Task>("MappingTheRealm.PathTo");
        pathToArea = pluginInterface.GetIpcSubscriber<uint, Vector3, float, bool, MovementOptions?, Task>("MappingTheRealm.PathToArea");
        stop = pluginInterface.GetIpcSubscriber<object>("MappingTheRealm.Stop");
    }

    public bool IsSupported => isReady.HasFunction && isPathingForCaller.HasFunction && isMoving.HasFunction && isPathfinding.HasFunction && pathTo.HasFunction && stop.HasAction;

    public bool IsReadySafe
    {
        get
        {
            if (!isReady.HasFunction) return false;
            try { return isReady.InvokeFunc(); }
            catch (IpcNotReadyError) { return false; }
        }
    }

    public bool IsPathingSafe
    {
        get
        {
            if (!isPathingForCaller.HasFunction) return false;
            try { return isPathingForCaller.InvokeFunc(); }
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

    public Task PathToAsync(uint territory, Vector3 position, CancellationToken token,
        MovementOptions? movementOptions = null) =>
        RunRouteAsync(() => pathTo.InvokeFunc(territory, position, movementOptions), token);

    public Task PathToAreaAsync(uint territory, Vector3 center, float radius, bool includeHeight, CancellationToken token,
        MovementOptions? movementOptions = null) =>
        RunRouteAsync(() => pathToArea.InvokeFunc(territory, center, radius, includeHeight, movementOptions), token);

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
