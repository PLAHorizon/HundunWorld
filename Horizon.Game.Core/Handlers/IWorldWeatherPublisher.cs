using Horizon.Orleans.Interface.World;

namespace Horizon.Game.Core.Handlers;

public interface IWorldWeatherPublisher
{
    Task PublishAsync(WorldWeatherBroadcastPayload payload);
}
