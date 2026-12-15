namespace FishNet.Object.Prediction
{
    /// <summary>
    /// ZGZ patch (a), not part of upstream FishNet (see ZGZ-PATCHES.txt in the package root): implemented by a
    /// <see cref="NetworkBehaviour"/> with a [Replicate] method that wants to decide on the server how many queued client
    /// replicates beyond the one FishNet runs each tick are run in the same tick (bounded catch-up). FishNet asks only on the
    /// server, only after it ran a queued replicate in that tick, and runs the returned number (clamped to the queue) right
    /// after it, oldest first, each as its own replicate call with <c>ReplicateState.Ticked | Created</c>. When a behaviour
    /// implements this interface, FishNet's own excess consume (<c>DropExcessiveReplicates</c> off) is not used for it.
    /// </summary>
    public interface IServerReplicateCatchUp
    {
        /// <summary>
        /// Server, once per tick after this tick's queued replicate ran: how many more queued replicates to run now.
        /// <paramref name="queued"/> is how many are still queued. Return 0 to run none.
        /// </summary>
        int GetServerCatchUpReplicates(int queued);
    }
}
