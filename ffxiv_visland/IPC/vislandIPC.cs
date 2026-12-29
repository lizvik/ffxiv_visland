using Dalamud.Plugin.Ipc;
using Newtonsoft.Json;
using System;
using System.Linq;
using visland.Gathering;
using visland.Helpers;

namespace visland.IPC;

public sealed class VislandIPC : IDisposable {
    private readonly ICallGateProvider<bool> _isRouteRunning;
    private readonly ICallGateProvider<bool> _isRoutePaused;
    private readonly ICallGateProvider<bool, object> _setRoutePaused;
    private readonly ICallGateProvider<object> _stopRoute;
    private readonly ICallGateProvider<string, bool, object> _startRoute;
    private bool _disposed;

    public VislandIPC() {
        _isRouteRunning = Service.Interface.GetIpcProvider<bool>("visland.IsRouteRunning");
        _isRouteRunning.RegisterFunc(() => Service.RouteExec.CurrentRoute != null && !Service.RouteExec.Paused);

        _isRoutePaused = Service.Interface.GetIpcProvider<bool>("visland.IsRoutePaused");
        _isRoutePaused.RegisterFunc(() => Service.RouteExec.Paused);

        _setRoutePaused = Service.Interface.GetIpcProvider<bool, object>("visland.SetRoutePaused");
        _setRoutePaused.RegisterAction(state => Service.RouteExec.Paused = state);

        _stopRoute = Service.Interface.GetIpcProvider<object>("visland.StopRoute");
        _stopRoute.RegisterAction(() => {
            Service.RareAnimalCapture.Stop();
            Service.RouteExec.Finish();
        });

        _startRoute = Service.Interface.GetIpcProvider<string, bool, object>("visland.StartRoute");
        _startRoute.RegisterAction((route, once) => {
            var (isBase64, json) = Utils.FromCompressedBase64(route);
            if (!isBase64 || string.IsNullOrWhiteSpace(json)) return;
            try {
                var parsed = JsonConvert.DeserializeObject<GatherRouteDB.Route>(json);
                if (parsed?.Waypoints == null) return;
                parsed.Waypoints.RemoveAll(wp => wp == null);
                if (parsed.Waypoints.Count == 0
                    || parsed.Waypoints.Any(wp => !float.IsFinite(wp.Position.X) || !float.IsFinite(wp.Position.Y)
                        || !float.IsFinite(wp.Position.Z) || !float.IsFinite(wp.Radius) || wp.Radius < 0))
                    return;
                parsed.Name ??= "";
                parsed.Group ??= "";
                Service.RouteExec.Start(parsed, 0, true, !once);
            }
            catch (JsonException ex) {
                Service.Log.Warning(ex, "visland.StartRoute received invalid route JSON");
            }
        });
    }

    public void Dispose() {
        if (_disposed) return;
        _disposed = true;
        _isRouteRunning.UnregisterFunc();
        _isRoutePaused.UnregisterFunc();
        _setRoutePaused.UnregisterAction();
        _stopRoute.UnregisterAction();
        _startRoute.UnregisterAction();
    }
}
