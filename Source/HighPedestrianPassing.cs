using System;
using UnityEngine;

namespace MoreCitizenInstances
{
    internal sealed partial class HighPedestrians
    {
        private int AdvanceWithCrowd(HighWalker walker, ref Vector3 center, uint frame)
        {
            HighPedestrianRoute route = walker.Route;
            HighPedestrianRoute.Cursor before = route.SaveCursor();
            Vector3 origin = center;
            float budget = walker.Speed * Stripes;
            int progress = route.Advance(ref center, budget, walker.View.PrefabIndex);
            Vector3 movement = center - origin;
            var view = walker.View;
            view.CollisionFlags = route.CollisionFlags;
            Vector3 push = NativePedestrianCollision.PushForHigh(this, view, view.Position, movement, frame);
            Vector3 forward = movement;
            forward.y = 0f;
            forward.Normalize();
            float along = Vector3.Dot(push, forward);
            if (progress >= 0 && Math.Abs(along) > 0.001f)
            {
                route.RestoreCursor(before);
                center = origin;
                progress = route.Advance(ref center, budget + along, walker.View.PrefabIndex);
                forward = center - origin;
                forward.y = 0f;
                forward.Normalize();
            }

            walker.View.CollisionFlags = route.CollisionFlags;
            if (forward.sqrMagnitude == 0f) return progress;
            Vector3 side = new Vector3(forward.z, 0f, -forward.x);
            float lateral = Vector3.Dot(walker.PassingOffset, side);
            lateral = push.sqrMagnitude > 0.000001f ? lateral + Vector3.Dot(push, side) : Mathf.MoveTowards(lateral, 0f, 0.12f);
            walker.PassingOffset = side * Mathf.Clamp(lateral, -route.PassingRoom, route.PassingRoom);
            return progress;
        }
    }
}
