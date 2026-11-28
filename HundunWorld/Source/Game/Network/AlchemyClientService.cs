using System;
using System.Linq;
using System.Threading.Tasks;
using Horizon.Game.Message.Network;
using ManagedHundunWorld.Network.Handlers;

namespace HundunWorld.Game.Network
{
    public sealed class AlchemyClientService
    {
        public static AlchemyClientService Instance { get; } = new();

        private readonly object _gate = new();
        private AlchemyMessageHandler _handler;
        private AlchemyRecipe[] _recipes = Array.Empty<AlchemyRecipe>();
        private AlchemyRecipe[] _learned = Array.Empty<AlchemyRecipe>();
        private ItemInfo[] _craftedItems = Array.Empty<ItemInfo>();
        private AlchemyMaterial[] _consumed = Array.Empty<AlchemyMaterial>();
        private AlchemyHistoryEntry[] _history = Array.Empty<AlchemyHistoryEntry>();
        private AlchemyResult _result;
        private string _lastNotice = string.Empty;
        private int _revision;
        private bool _pending;
        private string _activeOperationId = string.Empty;
        private long _consumedGold;
        private float _proficiency;
        private int _herbCount;
        private ulong _requestedStation;

        private AlchemyClientService() { }

        public int Revision { get { lock (_gate) return _revision; } }
        public bool Pending { get { lock (_gate) return _pending; } }
        public string LastNotice { get { lock (_gate) return _lastNotice; } }
        public long ConsumedGold { get { lock (_gate) return _consumedGold; } }
        public float Proficiency { get { lock (_gate) return _proficiency; } }
        public int HerbCount { get { lock (_gate) return _herbCount; } }
        public AlchemyResult? Result { get { lock (_gate) return _result; } }
        public AlchemyRecipe[] Recipes { get { lock (_gate) return (AlchemyRecipe[])_recipes.Clone(); } }
        public AlchemyRecipe[] LearnedRecipes { get { lock (_gate) return (AlchemyRecipe[])_learned.Clone(); } }
        public ItemInfo[] CraftedItems { get { lock (_gate) return (ItemInfo[])_craftedItems.Clone(); } }
        public AlchemyMaterial[] ConsumedMaterials { get { lock (_gate) return (AlchemyMaterial[])_consumed.Clone(); } }
        public AlchemyHistoryEntry[] History { get { lock (_gate) return (AlchemyHistoryEntry[])_history.Clone(); } }

        public void EnsureAttached()
        {
            var handler = HundunWorldGame.Instance?.NetworkManager?.GetHandler<AlchemyMessageHandler>();
            if (handler == null || ReferenceEquals(handler, _handler)) return;
            if (_handler != null) _handler.Responded -= OnResponded;
            _handler = handler;
            _handler.Responded += OnResponded;
        }

        public bool RequestList(ulong entityId)
        {
            if (!Send(entityId, 0, 0, 0, 2)) return false;
            lock (_gate) _requestedStation = entityId;
            return true;
        }

        public ulong TakeRequestedStation()
        {
            lock (_gate)
            {
                var value = _requestedStation;
                _requestedStation = 0;
                return value;
            }
        }

        public bool Learn(ulong entityId, int recipeId) => Send(entityId, recipeId, 0, 0, 1);

        public bool Craft(ulong entityId, AlchemyRecipe recipe)
        {
            return recipe != null && Send(entityId, recipe.RecipeId,
                recipe.RequiredPrimaryElement, recipe.RequiredSecondaryElement, 0);
        }

        private bool Send(ulong entityId, int recipeId, int primaryElement, int secondaryElement, int action)
        {
            EnsureAttached();
            var game = HundunWorldGame.Instance;
            var manager = game?.NetworkManager;
            if (manager == null || entityId == 0) return false;
            var operationId = "alchemy-" + Guid.NewGuid().ToString("N");
            lock (_gate)
            {
                if (_pending) return false;
                _pending = true;
                _activeOperationId = operationId;
            }
            _ = manager.SendAsync(new AlchemyRequest
            {
                CharacterId = game.PlayerId,
                EntityId = entityId,
                RecipeId = recipeId,
                PrimaryElement = primaryElement,
                SecondaryElement = secondaryElement,
                Action = action,
                OperationId = operationId
            }).ContinueWith(task =>
            {
                if (!task.IsFaulted && !task.IsCanceled) return;
                lock (_gate)
                {
                    if (_activeOperationId != operationId) return;
                    _pending = false;
                    _activeOperationId = string.Empty;
                    _lastNotice = "炼丹请求发送失败";
                    _revision++;
                }
            }, TaskScheduler.Default);
            return true;
        }

        private void OnResponded(AlchemyResponse response)
        {
            if (response == null) return;
            lock (_gate)
            {
                if (response.OperationId != _activeOperationId) return;
                _pending = false;
                _activeOperationId = string.Empty;
                _recipes = response.Recipes?.ToArray() ?? Array.Empty<AlchemyRecipe>();
                _learned = response.LearnedRecipes?.ToArray() ?? Array.Empty<AlchemyRecipe>();
                _craftedItems = response.CraftedItems?.ToArray() ?? Array.Empty<ItemInfo>();
                _consumed = response.ConsumedMaterials?.ToArray() ?? Array.Empty<AlchemyMaterial>();
                _history = response.History?.ToArray() ?? Array.Empty<AlchemyHistoryEntry>();
                _result = response.Result;
                _consumedGold = response.ConsumedGold;
                _proficiency = response.Proficiency;
                _herbCount = response.HerbCount;
                _lastNotice = response.Message ?? string.Empty;
                _revision++;
            }
        }
    }
}
