using System.Threading.Tasks;
using Orleans;

namespace Horizon.Orleans.Interface
{
    [global::Orleans.CodeGeneration.Version(1)]
    public interface IPlayerReportGrain : IGrainWithGuidKey
    {
        Task<long> ReportAsync(ulong reporterId, ulong targetId, string reason);
    }
}