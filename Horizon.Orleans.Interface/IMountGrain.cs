using Horizon.Game.Message.Network;
using Orleans;
using System.Threading.Tasks;

namespace Horizon.Orleans.Interface
{
    [global::Orleans.CodeGeneration.Version(1)]
    public interface IMountGrain : IGrainWithIntegerKey
    {
        Task<MountSyncMessage> ExecuteAsync(MountOperation operation, int mountTemplateId = 0, string appearanceId = "", long requestId = 0);
    }
}
