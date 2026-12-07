using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace MoreCitizenInstances
{
    public static class RoadObstacleApi
    {
        public struct Obstacle
        {
            public readonly Vector3 BasePosition;
            public readonly float Radius, Height;

            public Obstacle(Vector3 basePosition, float radius, float height)
            {
                BasePosition = basePosition;
                Radius = radius;
                Height = height;
            }
        }

        public delegate void Provider(ushort segmentId, ushort startNodeId, ushort endNodeId, IList<Obstacle> obstacles);

        private sealed class Registration : IDisposable
        {
            internal readonly string Owner;
            internal readonly Provider Callback;
            internal bool LoggedFailure;

            internal Registration(string owner, Provider callback)
            {
                Owner = owner;
                Callback = callback;
            }

            public void Dispose()
            {
                lock (Sync)
                {
                    Registration[] current = providers;
                    int index = Array.IndexOf(current, this);
                    if (index < 0) return;
                    var remaining = new Registration[current.Length - 1];
                    Array.Copy(current, 0, remaining, 0, index);
                    Array.Copy(current, index + 1, remaining, index, remaining.Length - index);
                    providers = remaining;
                    Invalidate();
                }
            }
        }

        private static readonly object Sync = new object();
        private static volatile Registration[] providers = new Registration[0];
        private static int revision;
        internal static int Revision { get { return Thread.VolatileRead(ref revision); } }
        [ThreadStatic] private static List<Obstacle> scratch;

        /// <summary>Registers a synchronous simulation-thread source of solid road and node objects.</summary>
        public static IDisposable Register(string owner, Provider provider)
        {
            if (string.IsNullOrEmpty(owner)) throw new ArgumentException("Supply the mod name.", "owner");
            if (provider == null) throw new ArgumentNullException("provider");
            var registration = new Registration(owner, provider);
            lock (Sync)
            {
                Registration[] current = providers;
                var next = new Registration[current.Length + 1];
                Array.Copy(current, next, current.Length);
                next[current.Length] = registration;
                providers = next;
                Invalidate();
            }
            return registration;
        }

        /// <summary>Refreshes obstacle caches on the next query after an independent layout change.</summary>
        public static void Invalidate()
        {
            Interlocked.Increment(ref revision);
        }

        internal static void Collect(ushort segment, ushort start, ushort end, List<RoadPropAvoidance.Obstacle> result)
        {
            Registration[] current = providers;
            if (current.Length == 0) return;
            List<Obstacle> buffer = scratch ?? (scratch = new List<Obstacle>());
            int limit = result.Count + 1024;
            foreach (Registration item in current)
            {
                if (result.Count >= limit) break;
                buffer.Clear();
                try { item.Callback(segment, start, end, buffer); }
                catch (Exception ex)
                {
                    if (!item.LoggedFailure)
                    {
                        item.LoggedFailure = true;
                        Diagnostics.Record("道路避障提供方失败 · " + item.Owner + " · " + ex.GetBaseException().Message);
                    }
                    continue;
                }
                int count = Math.Min(128, buffer.Count);
                for (int i = 0; i < count && result.Count < limit; i++)
                {
                    Obstacle obstacle = buffer[i];
                    Vector3 position = obstacle.BasePosition;
                    if (!(obstacle.Radius > 0f && obstacle.Radius <= 32f && obstacle.Height > 0f && obstacle.Height <= 128f)
                        || !RoadPropAvoidance.Finite(position.x) || !RoadPropAvoidance.Finite(position.y) ||
                        !RoadPropAvoidance.Finite(position.z)) continue;
                    result.Add(new RoadPropAvoidance.Obstacle
                        {Position = position, Radius = obstacle.Radius, Height = obstacle.Height});
                }
            }
            if (buffer.Capacity > 1024) scratch = null;
            else buffer.Clear();
        }
    }
}
