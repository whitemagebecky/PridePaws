using System;
using System.Collections.Generic;
using System.Numerics;

namespace PridePaws;

// Represents a single paw print. Properties are init-only so the tracker and renderer can share instances without modifying them.
public sealed class PawPrint
{
    // World-space position where the print was made.
    public Vector3 Position { get; init; }

    // Rotation of the print image, in radians.
    public float Rotation { get; init; }

    // Creation time in seconds
    public double CreatedAt { get; init; }

    // Sequential identifier used for node tracking, color selection, image selection, and alternating rotation.
    public int Sequence { get; init; }
}

// Pure managed logic: decides when to drop a new print and when old ones expire. It touches no native game memory.
public sealed class PawPrintTracker
{
    // Maximum number of prints kept alive at once
    public const int MaxPawPrints = 60;

    // The player must move at least this far (in yalms) from the last print before another one is made.
    // Without it, standing still stacks identical prints on top of each other.
    private const float MinimumStepDistance = 1f;

    // Prints alternate between leaning left and right by this angle.
    private const float PawPrintAngleOffset = 20f * MathF.PI / 180f;

    // Seconds a print lives. Set every frame from the config
    public float Duration { get; set; } = 30f;

    // Seconds between prints. Set every frame from the config. Technically, this is the minimum time between prints because a player also has to move
    public float Interval { get; set; } = 2.25f;

    // Always ordered oldest -> newest, because prints are only ever appended.
    // Expiry relies on this.
    private readonly List<PawPrint> pawPrints = new();

    private double lastPawPrintTime = double.NegativeInfinity;
    private Vector3? lastPawPrintPosition = null;
    private int sequence = 0;

    public IReadOnlyList<PawPrint> PawPrints => pawPrints;

    // The clock used for creation times and fading, in seconds.
    internal static double Now => Environment.TickCount64 / 1000.0;

    // Called once per frame: removes expired prints and adds a new one if enough time has passed and the player has moved far enough.
    public void Update(Vector3 position, float rotation)
    {
        double currentTime = Now;

        // Expired prints are always at the beginning of the list.
        // Remove them in a single operation without allocating a predicate closure.
        int expiredCount = 0;
        while (expiredCount < pawPrints.Count &&
               currentTime - pawPrints[expiredCount].CreatedAt >= Duration)
        {
            expiredCount++;
        }

        if (expiredCount > 0)
        {
            pawPrints.RemoveRange(0, expiredCount);
        }

        bool intervalElapsed = currentTime - lastPawPrintTime >= Interval;

        // Compare squared distances to avoid an unnecessary square root.
        // Allow immediate placement if there is no previous print position.
        bool movedEnough = lastPawPrintPosition is not Vector3 lastPosition ||
                           Vector3.DistanceSquared(position, lastPosition) >=
                           MinimumStepDistance * MinimumStepDistance;

        if (intervalElapsed && movedEnough)
        {
            // Alternate between left and right angles to imitate natural footsteps.
            float alternatingAngle = (sequence % 2 == 0)
                ? -PawPrintAngleOffset
                : PawPrintAngleOffset;

            // The player's rotation is the direction they face; the paw image is drawn rotated by (PI - facing) so it points forward.
            float pawPrintRotation = MathF.PI - rotation + alternatingAngle;

            pawPrints.Add(new PawPrint
            {
                Position = position,
                Rotation = pawPrintRotation,
                CreatedAt = currentTime,
                Sequence = sequence
            });

            sequence++;
            lastPawPrintTime = currentTime;
            lastPawPrintPosition = position;
        }

        // Enforce the cap by dropping the oldest prints in one operation.
        if (pawPrints.Count > MaxPawPrints)
        {
            pawPrints.RemoveRange(0, pawPrints.Count - MaxPawPrints);
        }
    }

    // Removes all prints and resets placement timing and position.
    // Preserves the sequence counter.
    public void Clear()
    {
        pawPrints.Clear();
        lastPawPrintTime = double.NegativeInfinity;
        lastPawPrintPosition = null;
    }
}
