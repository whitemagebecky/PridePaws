using System;
using System.Collections.Generic;
using System.Numerics;

namespace PridePaws;

/// <summary>
/// One footprint in the trail. Instances are immutable (init-only), so the
/// tracker and the renderer can share them without copying.
/// </summary>
public sealed class PawPrint
{
    /// <summary>World-space position where the print was made.</summary>
    public Vector3 Position { get; init; }

    /// <summary>Rotation of the print image, in radians.</summary>
    public float Rotation { get; init; }

    /// <summary>Creation time in seconds, from <see cref="PawPrintTracker.Now"/>.</summary>
    public double CreatedAt { get; init; }

    /// <summary>
    /// Unique, ever-increasing number for this print. It is never reset, not
    /// even by <see cref="PawPrintTracker.Clear"/>. The renderer uses it as the
    /// key for the native node it created for this print, and as the index into
    /// the texture, color and left/right pattern.
    /// If it were reset to 0, a new print could be mistaken for an old print
    /// whose native node is still alive.
    /// </summary>
    public int Sequence { get; init; }
}

/// <summary>
/// Pure managed logic: decides when to drop a new print and when old ones
/// expire. It touches no native game memory.
/// </summary>
public sealed class PawPrintTracker
{
    /// <summary>Maximum number of prints kept alive at once.</summary>
    public const int MaxPawPrints = 60;

    /// <summary>
    /// The player must move at least this far (in yalms) from the last print
    /// before another one is made. Without it, standing still stacks identical
    /// prints on top of each other.
    /// </summary>
    private const float MinimumStepDistance = 1f;

    // Prints alternate between leaning left and right by this angle.
    private const float PawPrintAngleOffset = 20f * MathF.PI / 180f;

    /// <summary>Seconds a print lives. Set every frame from the config.</summary>
    public float Duration { get; set; } = 30f;

    /// <summary>Seconds between prints. Set every frame from the config.</summary>
    public float Interval { get; set; } = 2.25f;

    // Always ordered oldest -> newest, because prints are only ever appended.
    // Expiry relies on this.
    private readonly List<PawPrint> pawPrints = new();

    private double lastPawPrintTime = double.NegativeInfinity;
    private Vector3? lastPawPrintPosition = null;
    private int sequence = 0;

    public IReadOnlyList<PawPrint> PawPrints => pawPrints;

    /// <summary>
    /// The clock used for creation times and fading, in seconds. It is shared
    /// with the renderer so both always use the same time base.
    /// Environment.TickCount64 is monotonic, so it is unaffected by the player
    /// changing the system clock.
    /// </summary>
    internal static double Now => Environment.TickCount64 / 1000.0;

    /// <summary>
    /// Called once per frame: removes expired prints and adds a new one if
    /// enough time has passed and the player has moved far enough.
    /// </summary>
    public void Update(Vector3 position, float rotation)
    {
        double currentTime = Now;

        // Because the list is ordered oldest -> newest, expired prints form a
        // prefix. Count them and remove them with a single RemoveRange call,
        // which avoids the closure allocation that RemoveAll(lambda) makes
        // every frame.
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

        bool movedEnough = lastPawPrintPosition is not Vector3 lastPosition ||
                           Vector3.DistanceSquared(position, lastPosition) >=
                           MinimumStepDistance * MinimumStepDistance;

        if (intervalElapsed && movedEnough)
        {
            // Alternates paw print leaning for aesthetic purposes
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

    /// <summary>
    /// Removes all prints and restarts the timing. Intentionally does NOT
    /// reset <see cref="sequence"/>; see <see cref="PawPrint.Sequence"/>.
    /// </summary>
    public void Clear()
    {
        pawPrints.Clear();
        lastPawPrintTime = double.NegativeInfinity;
        lastPawPrintPosition = null;
    }
}
