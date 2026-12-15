using System;
using System.Collections.Generic;
using System.Reflection;
using GameKit.Dependencies.Utilities;
using UnityEngine;

namespace Game.Net.FishNet
{
    /// <summary>
    /// Server: how many received inputs of a player wait in FishNet's replicate queue (ADR 005 round 1 instrumentation,
    /// <see cref="InputQueueStats"/>). FishNet 4.7.5 keeps them in a codegen field
    /// <c>_replicatesQueue___&lt;ReplicateMethod&gt;</c> of type <c>BasicQueue&lt;ReplicateDataContainer&lt;T&gt;&gt;</c>, which has no
    /// public accessor (and <c>ReplicateDataContainer</c> is internal). The field and a <c>Count</c> reader are found once
    /// per component type by reflection; reading the count then costs one delegate call and allocates nothing. Returns -1
    /// when the field is not there (a FishNet update renamed it): the stats then show no samples, nothing breaks.
    /// Server only (Mono); never used on WebGL clients.
    /// </summary>
    internal static class ReplicateQueueProbe
    {
        private sealed class Accessor
        {
            public FieldInfo Field;
            public Func<object, int> Count;
        }

        private static readonly Dictionary<(Type, string), Accessor> Accessors = new Dictionary<(Type, string), Accessor>();
        private static bool _warned;

        /// <summary>Finds the queue of the replicate method <paramref name="replicateMethod"/> on <paramref name="owner"/>; null when missing.</summary>
        public static object FindQueue(object owner, string replicateMethod, out Func<object, int> count)
        {
            count = null;
            var accessor = Resolve(owner.GetType(), replicateMethod);
            if (accessor == null)
            {
                return null;
            }

            count = accessor.Count;
            return accessor.Field.GetValue(owner);
        }

        private static Accessor Resolve(Type type, string replicateMethod)
        {
            var key = (type, replicateMethod);
            if (Accessors.TryGetValue(key, out var accessor))
            {
                return accessor;
            }

            try
            {
                var field = type.GetField("_replicatesQueue___" + replicateMethod,
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                var queueType = field?.FieldType;
                if (queueType != null && queueType.IsGenericType &&
                    queueType.GetGenericTypeDefinition() == typeof(BasicQueue<>))
                {
                    var reader = typeof(ReplicateQueueProbe).GetMethod(nameof(CountOf), BindingFlags.Static | BindingFlags.NonPublic)
                        .MakeGenericMethod(queueType.GetGenericArguments()[0]);
                    accessor = new Accessor
                    {
                        Field = field,
                        Count = (Func<object, int>)Delegate.CreateDelegate(typeof(Func<object, int>), reader),
                    };
                }
            }
            catch (Exception e) when (e is ArgumentException || e is InvalidOperationException ||
                                      e is NotSupportedException || e is MemberAccessException)
            {
                accessor = null;
            }

            if (accessor == null && !_warned)
            {
                _warned = true;
                Debug.LogWarning($"[Net] no FishNet replicate queue field on {type.Name}.{replicateMethod}: the input-queue " +
                                 "depth stats are off (FishNet's codegen naming changed?).");
            }

            Accessors[key] = accessor;
            return accessor;
        }

        private static int CountOf<T>(object queue) => queue is BasicQueue<T> basic ? basic.Count : -1;
    }
}
