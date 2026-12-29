using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Unity.Services.Core;
using UnityEngine;
using UnityEngine.Purchasing;

namespace BeachHero
{
    public enum PurchaseItemType
    {
        None,
        StoreProduct,
        BoatSkin
    }
    [Serializable]
    public class IAPPayData
    {
        public string Payload;
        public string Store;
        public string TransactionID;
    }
    [Serializable]
    public class IAPPayload
    {
        public string json;
        public string signature;
        public IAPPayloadData payloadData;
    }
    [Serializable]
    public class IAPPayloadData
    {
        public string orderId;
        public string packageName;
        public string productId;
        public long purchaseTime;
        public int purchaseState;
        public string purchaseToken;
        public int quantity;
        public bool acknowledged;
    }
    public class StoreManager : MonoBehaviour
    {
        #region INspector Variables
        [SerializeField] private StoreDatabaseSO storeDatabase;
        [SerializeField] private BoatSkinDatabaseSO boatSkinDatabase;
        #endregion

        #region Private Variables
        private StoreController m_StoreController; // The Unity Purchasing system.
        private PurchaseItemType currentPurchaseItemType;
        private int currentIndex;
        private int coinBalance;
        private string defaultPrice = "$0.01"; // Default price for products that do not have a real money cost set.
        #endregion

        #region Actions
        public event Action<bool> OnStoreItemPurchaseAction;
        public event Action OnBoatPurchaseFail;
        public event Action OnCoinsBalanceChange;
        public event Action OnNoAdsPurchased;
        #endregion

        #region Properties
        public int CoinsBalance
        {
            get => SaveSystem.CurrentData != null ? SaveSystem.CurrentData.coins : IntUtils.DEFAULT_COINS_BALANCE;
            private set => SetCoinsBalance(value, true);
        }
        #endregion

        #region Initialisation
        public void Init()
        {
            InitializeServices();
        }
        private async void InitializeServices()
        {
            await UnityServices.InitializeAsync();

            // Get StoreController
            m_StoreController = UnityIAPServices.StoreController();

            //Store
            m_StoreController.OnStoreConnected += OnStoreConnected;
            m_StoreController.OnStoreDisconnected += OnStoreDisconnected;

            //Products
            m_StoreController.OnProductsFetched += OnProductsFetched;
            m_StoreController.OnProductsFetchFailed += OnProductsFetchFailed;

            //Purchases
            m_StoreController.OnPurchasePending += OnPurchasePending;
            m_StoreController.OnPurchaseFailed += OnPurchaseFailed;
            m_StoreController.OnPurchasesFetched += OnPurchasesFetched;
            m_StoreController.OnPurchasesFetchFailed += OnPurchasesFetchFailed;
            m_StoreController.OnPurchaseDeferred += OnPurchaseDeferred;


            // Add Real Money Products from Store Database
            var catalogProvider = new CatalogProvider();
            foreach (var product in storeDatabase.RealMoneyProducts)
            {
                if (!string.IsNullOrEmpty(product.Id))
                {
                    catalogProvider.AddProduct(product.Id, product.Type);
                }
            }

            // Add Boat Skins that are for sale with real money
            //foreach (var boatSkin in boatSkinDatabase.BoatSkins)
            //{
            //    if (boatSkin.IsRealMoney && !boatSkin.IsDefaultBoat && !string.IsNullOrEmpty(boatSkin.ID))
            //    {
            //        catalogProvider.AddProduct(boatSkin.ID, boatSkin.ProductType);
            //    }
            //}
            await m_StoreController.Connect();
            // Fetch products from store
            catalogProvider.FetchProducts(list => m_StoreController.FetchProducts(list));
        }
        #endregion

        #region Handle StoreController Methods
        //Store
        private void OnStoreDisconnected(StoreConnectionFailureDescription failure)
        {
            DebugUtils.LogError("StoreConnectionFailureDescriptionReason:" + failure.Message);
        }
        private void OnStoreConnected()
        {
            DebugUtils.Log("Connected to Store:");
        }

        //Products
        private void OnProductsFetched(List<Product> products)
        {
            // Fetch purchases for successfully retrieved products
            m_StoreController.FetchPurchases();

            for (int t = 0; t < products.Count; t++)
            {
                var item = products[t];

                if (!string.Equals(defaultPrice, item.metadata.localizedPriceString))
                {
                    //Boat Skin
                    //if (item.definition.id.Contains("boat", StringComparison.OrdinalIgnoreCase))
                    //{
                    //    BoatSkinSO boatSkin = GameController.GetInstance.SkinController.GetBoatSkinByID(item.definition.id);
                    //    if (boatSkin != null)
                    //    {
                    //        boatSkin.SetRealMoneyCost(item.metadata.localizedPriceString);
                    //    }
                    //}
                    //else
                    //{
                    //Store Product
                    RealMoneyProduct storeProduct = GetRealMoneyProduct(item.definition.id);
                    if (storeProduct != null)
                    {
                        string fontSafePrice = GetFontSafePrice(item.metadata);
                        if (!string.IsNullOrEmpty(fontSafePrice))
                        {
                            storeProduct.realMoneyCost = fontSafePrice;
                        }
                    }
                    //   }
                }
            }
            DebugUtils.Log("Store initialized with products: ");
        }
        private static string GetFontSafePrice(ProductMetadata metadata)
        {
            if (metadata == null)
            {
                return string.Empty;
            }

            if (string.IsNullOrWhiteSpace(metadata.isoCurrencyCode))
            {
                return metadata.localizedPriceString;
            }

            // Store-provided currency symbols are not guaranteed to exist in the UI font.
            // ISO codes are ASCII and still identify the exact currency unambiguously.
            string price = metadata.localizedPrice.ToString(CultureInfo.InvariantCulture);
            return $"{metadata.isoCurrencyCode} {price}";
        }

        private void OnProductsFetchFailed(ProductFetchFailed failure)
        {
            DebugUtils.LogError("OnProductsFetchFailed FailureReason: " + failure.FailureReason);
        }

        //Purchase methods
        private void OnPurchasePending(PendingOrder order)
        {
            string transactionId = order.Info.TransactionID;
            var items = order.CartOrdered.Items();
            if (string.IsNullOrEmpty(transactionId) || string.IsNullOrEmpty(order.Info.Receipt) ||
                items.Count == 0 || items.Any(item => GetRealMoneyProduct(item.Product.definition.id) == null))
            {
                DebugUtils.LogError("Pending purchase has no receipt, transaction ID, or matching store product.");
                return;
            }

            var data = SaveSystem.CurrentData;
            data.fulfilledStoreOrders ??= new List<string>();
            if (!data.fulfilledStoreOrders.Contains(transactionId))
            {
                int googleQuantity = GooglePurchaseQuantity(order);
                foreach (var item in items)
                {
                    var product = GetRealMoneyProduct(item.Product.definition.id);
                    int quantity = items.Count == 1 ? Math.Max(item.Quantity, googleQuantity) : item.Quantity;
                    ApplyRewards(data, product.rewards, quantity);
                }
                data.fulfilledStoreOrders.Add(transactionId);
            }

            // Persist both the rewards and their transaction ID before acknowledging delivery.
            SavePurchase();
            if (items.Any(item => item.Product.definition.id == "no_ads")) NoAdsPurchased();
            m_StoreController.ConfirmPurchase(order);
            OnStoreItemPurchaseAction?.Invoke(true);
        }

        private static int GooglePurchaseQuantity(PendingOrder order)
        {
            // This SDK can construct a Google cart with quantity 1 even for multi-quantity orders.
            var receipt = JsonUtility.FromJson<IAPPayData>(order.Info.Receipt);
            if (receipt?.Store != "GooglePlay" || string.IsNullOrEmpty(receipt.Payload)) return 1;
            var payload = JsonUtility.FromJson<IAPPayload>(receipt.Payload);
            if (string.IsNullOrEmpty(payload?.json)) return 1;
            return Math.Max(1, JsonUtility.FromJson<IAPPayloadData>(payload.json).quantity);
        }

        private void OnPurchaseDeferred(DeferredOrder deferredOrder)
        {
            DebugUtils.Log($"OnPurchaseDeferred: {deferredOrder.Info.PurchasedProductInfo}");
        }
        private void OnPurchaseFailed(FailedOrder failedOrder)
        {
            if (currentPurchaseItemType == PurchaseItemType.StoreProduct)
            {
                OnStoreItemPurchaseAction?.Invoke(false);
            }
            else
            {
                OnBoatPurchaseFail?.Invoke();
            }
            DebugUtils.LogError($"OnPurchaseFailed for Store Product: {failedOrder.FailureReason}");
        }
        private void OnPurchasesFetched(Orders orders)
        {
            // Store the confirmed orders for later access
            foreach (var order in orders.ConfirmedOrders)
            {
                foreach (var product in order.CartOrdered.Items())
                {
                    var storeProduct = product.Product;
                    DebugUtils.Log($"Fetched purchase for Store : {storeProduct.definition.id}, Quantity: {product.Quantity}");
                    if (storeProduct.definition.id == "no_ads")
                    {
                        NoAdsPurchased();
                    }
                }
            }
        }
        private void OnPurchasesFetchFailed(PurchasesFetchFailureDescription failure)
        {
            DebugUtils.LogError($"OnPurchasesFetchFailed for Store Product: {failure.FailureReason}");
        }
        #endregion

        #region Purchase with Coins
        public void BuyStoreItemWithCoins(int index)
        {
            var product = GetCoinsProduct(index);
            if (product == null || CoinsBalance < product.gameCurrencyCost)
            {
                HandleInSufficientCoins();
                return;
            }

            var data = SaveSystem.CurrentData;
            data.coins -= product.gameCurrencyCost;
            ApplyRewards(data, product.rewards, 1);
            SavePurchase();
            OnStoreItemPurchaseAction?.Invoke(true);
        }

        private static void ApplyRewards(GameData data, StoreReward[] rewards, int quantity)
        {
            foreach (var reward in rewards)
            {
                switch (reward.itemType)
                {
                    case StoreItemType.Shield: data.shieldBalance += reward.quantity * quantity; break;
                    case StoreItemType.SpeedBoost: data.speedBoostBalance += reward.quantity * quantity; break;
                    case StoreItemType.Coins: data.coins += reward.quantity * quantity; break;
                    case StoreItemType.NoAds: data.noAdsPurchased = true; break;
                }
            }
        }

        private void SavePurchase()
        {
            SaveSystem.SaveGameData();
            PlayGamesController.GetInstance.SaveDataInCloud();
            GameController.GetInstance.PowerupController.Init();
            OnCoinsBalanceChange?.Invoke();
        }

        #region Boats

        //Boats/Boat Skins
        public void BuyBoatWithCoins(int index)
        {
            SkinController skinController = GameController.GetInstance.SkinController;
            BoatSkinSO boatSkin = skinController.GetBoatSkinByIndex(index);
            if (CoinsBalance >= boatSkin.CoinCost)
            {
                skinController.UnlockBoatSkin(index);
                DeductCoinsBalance(boatSkin.CoinCost);
            }
            else
            {
                HandleInSufficientCoins();
            }
        }

        public void BuyBoatColorWithCoins(int boatIndex, int colorIndex)
        {
            SkinController skinController = GameController.GetInstance.SkinController;
            BoatSkinSO boatSkin = skinController.GetBoatSkinByIndex(boatIndex);
            if (CoinsBalance >= boatSkin.SkinColors[colorIndex].coinCost)
            {
                skinController.UnlockBoatSkinColor(boatIndex, colorIndex);
                DeductCoinsBalance(boatSkin.SkinColors[colorIndex].coinCost);
            }
            else
            {
                HandleInSufficientCoins();
            }
        }
        #endregion

        #endregion

        #region Coins Balance Management
        public void IncrementCoinsBalance(int amount, bool saveToCloud = true)
        {
            SetCoinsBalance(CoinsBalance + amount, saveToCloud);
            DebugUtils.Log($"Game currency balance increased by {amount}. New balance: {CoinsBalance}");
        }

        private void SetCoinsBalance(int value, bool saveToCloud)
        {
            coinBalance = value;
            SaveSystem.CurrentData.coins = coinBalance;
            SaveSystem.SaveGameData();

            if (saveToCloud)
            {
                PlayGamesController.GetInstance.SaveDataInCloud();
            }

            OnCoinsBalanceChange?.Invoke();
        }

        public void DeductCoinsBalance(int cost)
        {
            if (CoinsBalance >= cost)
            {
                CoinsBalance -= cost;
                DebugUtils.Log($"Game currency balance decreased by {cost}. New balance: {CoinsBalance}");
            }
            else
            {
                DebugUtils.LogError("Not enough game currency to deduct.");
            }
        }
        private void HandleInSufficientCoins()
        {
            UIController.GetInstance.ScreenEvent(ScreenType.Purchase, UIScreenEvent.Push, ScreenTabType.InsufficientGameCurrency);
        }
        #endregion

        #region Purchase With Real Money
        public void PurchaseWithRealMoney(int index, PurchaseItemType purchaseItemType)
        {
            currentIndex = index;
            currentPurchaseItemType = purchaseItemType;

            //if (currentPurchaseItemType == PurchaseItemType.BoatSkin)
            //{
            //    string productID = GameController.GetInstance.SkinController.GetBoatSkinByIndex(currentIndex).ID;
            //    m_StoreController.PurchaseProduct(productID);
            //}
            //else
            //{
            m_StoreController.PurchaseProduct(GetRealMoneyProductID(currentIndex));
            //}
        }

        public void RetryPurchase()
        {
            if (currentPurchaseItemType == PurchaseItemType.BoatSkin)
            {
                string productID = GameController.GetInstance.SkinController.GetBoatSkinByIndex(currentIndex).ID;
                m_StoreController.PurchaseProduct(productID);
            }
            else
            {
                m_StoreController.PurchaseProduct(GetRealMoneyProductID(currentIndex));
            }
        }

        public void NoAdsPurchased()
        {
            if (!SaveSystem.CurrentData.noAdsPurchased)
            {
                SaveSystem.CurrentData.noAdsPurchased = true;
                SaveSystem.SaveGameData();
                PlayGamesController.GetInstance.SaveDataInCloud();
            }
            SaveSystem.SaveBool(StringUtils.NO_ADS_PURCHASED, true);
            if (AdController.Exists) AdController.GetInstance.RemovePurchasedAds();
            OnNoAdsPurchased?.Invoke();
        }

        #endregion

        #region Get Coins Helpers
        public GameCurrencyProduct GetCoinsProduct(int index)
        {
            foreach (var product in storeDatabase.GameCurrencyProducts)
            {
                if (product.index == index)
                {
                    return product;
                }
            }
            return null;
        }
        #endregion

        #region Get Real Money Helpers 
        public RealMoneyProduct GetRealMoneyProduct(int index)
        {
            foreach (var product in storeDatabase.RealMoneyProducts)
            {
                if (product.index == index)
                {
                    return product;
                }
            }
            return null;
        }
        public RealMoneyProduct GetRealMoneyProduct(string id)
        {
            foreach (var product in storeDatabase.RealMoneyProducts)
            {
                if (string.Equals(product.Id, id, System.StringComparison.OrdinalIgnoreCase))
                {
                    return product;
                }
            }
            return null;
        }
        public string GetRealMoneyProductID(int index)
        {
            foreach (var product in storeDatabase.RealMoneyProducts)
            {
                if (product.index == index)
                {
                    return product.Id;
                }
            }
            return string.Empty;
        }
        #endregion
    }
}
