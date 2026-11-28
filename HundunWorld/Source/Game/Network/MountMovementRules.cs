using System;
using Horizon.Game.Message.Network;

namespace HundunWorld.Game.Network
{
    public static class MountMovementRules
    {
        public static float Multiplier(MountSnapshotData snapshot, ulong snapshotCharacterId,
            ulong currentPlayerId, bool accepted)
        {
            if (!accepted || snapshot == null || currentPlayerId == 0
                || snapshotCharacterId != currentPlayerId)
                return 1f;

            return 1f + Math.Clamp(snapshot.SpeedBonusBps, 0, 10000) / 10000f;
        }
    }
}
