using System;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;

namespace visland.Gathering;

internal static class GroundCollision {
    public static Vector3? FloorAt(float x, float z) {
        ReadOnlySpan<(float dx, float dz)> offsets = [
            (0, 0), (1, 0), (-1, 0), (0, 1), (0, -1),
            (2, 0), (-2, 0), (0, 2), (0, -2),
        ];
        foreach (var (dx, dz) in offsets) {
            var start = new Vector3(x + dx, 1000, z + dz);
            if (BGCollisionModule.RaycastMaterialFilter(start, -Vector3.UnitY, out var hit, 2000))
                return hit.Point;
        }
        return null;
    }
}
