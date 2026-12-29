using UnityEngine;

namespace BeachHero
{
    public enum NetworkActionType
    {
        None,
        RewardedAd,
        Leaderboard,
        StorePurchase
    }

    public static class NetworkController
    {
        private static NetworkActionType lastNetworkAction = NetworkActionType.None;

        public static bool IsInternetAvailable => Application.internetReachability != NetworkReachability.NotReachable;

        private static System.Action<GoogleMobileAds.Api.Reward> retryReward;

        public static void CancelRetry()
        {
            lastNetworkAction = NetworkActionType.None;
            retryReward = null;
        }

        public static void ShowNoInternetScreen(NetworkActionType actionType,
            System.Action<GoogleMobileAds.Api.Reward> reward = null)
        {
            retryReward = reward;
            lastNetworkAction = actionType;
            UIController.GetInstance.ScreenEvent(ScreenType.NoInternet, UIScreenEvent.Push);
        }

        public static void ExecuteRetry()
        {
            var retry = lastNetworkAction;
            var reward = retryReward;
            CancelRetry();
            switch (retry)
            {
                case NetworkActionType.RewardedAd:
                    AdController.GetInstance.ShowRewardedAd(reward);
                    break;

                case NetworkActionType.Leaderboard:
                    if (IsInternetAvailable)
                    {
                        PlayGamesController.GetInstance.ShowLeaderboardUI();
                    }
                    break;

                case NetworkActionType.StorePurchase:
                    // Reserved for Store purchase retries
                    break;
            }
        }
    }
}
