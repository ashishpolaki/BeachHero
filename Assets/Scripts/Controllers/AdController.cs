using GoogleMobileAds.Api;
using System;
using System.Collections;
using UnityEngine;

namespace BeachHero
{
    public class AdController : SingleTon<AdController>
    {
        private BannerView bannerView;
        private InterstitialAd interstitial;
        private NativeOverlayAd _nativeOverlayAd;
        private RewardedAd rewardedAd;

        private bool loadingReward, loadingInterstitial, loadingNative;
        private bool showingReward, showingInterstitial;
        private bool bannerWanted, bannerLoaded, bannerDeferredOffline;
        private float bannerRetryAt;
        private int nativeGeneration;
        private bool wasOnline, wasEnabled, wasBannerEnabled, wasInterstitialEnabled;
        private bool AdsEnabled => adsReady && RemoteConfig.GetInstance.IsAllAdsEnabled;
        private bool AllowInterstitial => AdsEnabled && RemoteConfig.GetInstance.IsInterstitialAdsEnabled && !NoAdsPurchased();
        private bool AllowBanner => AdsEnabled && RemoteConfig.GetInstance.IsBannerAdsEnabled && !NoAdsPurchased();
        private bool skipNextInterstitial = false;
        private int interstitialCounter = 0;
        private string gameName = "Beach Hero";


        #region Ad Id's
        // test id's ----------------------------------------
        //private readonly string androidAppId = "ca-app-pub-3940256099942544~3347511713";
        //private readonly string androidRewardedAdId = "ca-app-pub-3940256099942544/5224354917";
        //private readonly string androidInterstitialAdId = "ca-app-pub-3940256099942544/1033173712";
        //private readonly string androidBannerAdId = "ca-app-pub-3940256099942544/6300978111";
        //private readonly string androidNativeOverlayAdId = "ca-app-pub-3940256099942544/2247696110";

        //private readonly string iosAppId = "ca-app-pub-3940256099942544~1458002511";
        //private readonly string iosBannerAdId = "ca-app-pub-3940256099942544/2934735716";
        //private readonly string iosInterstitialAdID = "ca-app-pub-3940256099942544/4411468910";
        //private readonly string iosNativeOverlayAdId = "ca-app-pub-3940256099942544/3986624511";
        //private readonly string iosRewardedAdId = "ca-app-pub-3940256099942544/1712485313";

        // orginal id's -------------------------------------
        private string androidAppId = "ca-app-pub-9358123754024746~1633649821";
        private string androidRewardedAdId = "ca-app-pub-9358123754024746/5276185434";
        private string androidInterstitialAdId = "ca-app-pub-9358123754024746/4837201738";
        private string androidBannerAdId = "ca-app-pub-9358123754024746/6409681398";
        private readonly string androidNativeOverlayAdId = "ca-app-pub-3940256099942544/2247696110"; //Test ID

        //private string iosAppId = "";
        //private string iosBannerAdId = "";
        //private string iosInterstitialAdID = "";
        //private string iosRewardedAdId = "";
        #endregion

        #region Initialize

        private bool initializationStarted;
        private bool adsReady;

        public void Init()
        {
            if (initializationStarted)
                return;

#if UNITY_ANDROID
            // Treat all players as children, including users whose age is unknown.
            // Set these limits before initialization because adapters may preload ads.
            var configuration = new RequestConfiguration
            {
                TagForChildDirectedTreatment = TagForChildDirectedTreatment.True,
                MaxAdContentRating = MaxAdContentRating.G
            };
            MobileAds.SetRequestConfiguration(configuration);
#endif
            MobileAds.SetiOSAppPauseOnBackground(true);
            MobileAds.RaiseAdEventsOnUnityMainThread = true;
            initializationStarted = true;
            MobileAds.Initialize(async status =>
            {
                await Awaitable.MainThreadAsync();
                if (this == null)
                    return;

                if (status == null)
                {
                    initializationStarted = false;
                    DebugUtils.LogError("AdMob initialization failed.");
                    return;
                }

#if UNITY_ANDROID
                // Android requires initialization before changing the publisher first-party ID.
                configuration.PublisherFirstPartyIdEnabled = false;
                MobileAds.SetRequestConfiguration(configuration);
#endif
                adsReady = true;
                SaveSystem.CloudProgressMerged += HandleCloudProgressMerged;
                RefreshAvailability();
                InvokeRepeating(nameof(RefreshAvailability), 2f, 2f);
            });
        }

        private AdRequest CreateAdRequest()
        {
            AdRequest adRequest = new AdRequest();
            adRequest.Keywords.Add(gameName);
            return adRequest;
        }
        private void RefreshAvailability()
        {
            bool online = NetworkController.IsInternetAvailable;
            bool enabledNow = AdsEnabled;
            bool bannerEnabled = enabledNow && RemoteConfig.GetInstance.IsBannerAdsEnabled;
            bool interstitialEnabled = enabledNow && RemoteConfig.GetInstance.IsInterstitialAdsEnabled;
            bool reconnect = online && !wasOnline;
            if (!bannerEnabled && bannerView != null) DestroyBannerAd();
            if (!interstitialEnabled && !showingInterstitial && interstitial != null)
            {
                interstitial.Destroy();
                interstitial = null;
            }
            if (!enabledNow && (_nativeOverlayAd != null || loadingNative)) DestroyNativeAd();
            if (!enabledNow && !showingReward && rewardedAd != null)
            {
                rewardedAd.Destroy();
                rewardedAd = null;
            }
            if (online && enabledNow)
            {
                if (reconnect || !wasEnabled) RequestRewardedAD();
                if (reconnect || (!wasInterstitialEnabled && interstitialEnabled)) RequestInterstitial();
                if (bannerWanted && (reconnect || bannerDeferredOffline))
                    ShowBanner();
                else if (reconnect || (!wasBannerEnabled && bannerEnabled) ||
                    (bannerEnabled && bannerRetryAt > 0 && Time.unscaledTime >= bannerRetryAt))
                    RequestBanner();
            }
            wasOnline = online;
            wasEnabled = enabledNow;
            wasBannerEnabled = bannerEnabled;
            wasInterstitialEnabled = interstitialEnabled;
        }

        public void RequestADs()
        {
            RequestBanner();
            RequestInterstitial();
            RequestRewardedAD();
        }

        private void HandleCloudProgressMerged()
        {
            if (SaveSystem.CurrentData?.noAdsPurchased == true)
                RemovePurchasedAds();
        }

        public void RemovePurchasedAds()
        {
            HideBanner();
            DestroyBannerAd();
            DestroyNativeAd();
            if (!showingInterstitial)
            {
                interstitial?.Destroy();
                interstitial = null;
            }
        }

        private void OnDestroy()
        {
            adsReady = false;
            SaveSystem.CloudProgressMerged -= HandleCloudProgressMerged;
            CancelInvoke();
            DestroyBannerAd();
            DestroyNativeAd();
            rewardedAd?.Destroy();
            interstitial?.Destroy();
            rewardedAd = null;
            interstitial = null;
        }
        #endregion

        #region No Ads
        public bool NoAdsPurchased()
        {
            return SaveSystem.CurrentData?.noAdsPurchased == true ||
                SaveSystem.LoadBool(StringUtils.NO_ADS_PURCHASED, false);
        }
        #endregion

        #region NativeOverlay AD
        public void RequestNativeOverlay()
        {
            if (!AdsEnabled || loadingNative || NoAdsPurchased() || !NetworkController.IsInternetAvailable)
            {
                return;
            }
            // These ad units are configured to always serve test ads.
#if UNITY_ANDROID
            string _adUnitId = androidNativeOverlayAdId;
#elif UNITY_IOS
   string _adUnitId = iosNativeOverlayAdId;
#else
   string _adUnitId = "unused";
#endif
            // Clean up the old ad before loading a new one.
            if (string.IsNullOrWhiteSpace(_adUnitId)) return;
            if (_nativeOverlayAd != null)
            {
                DestroyNativeAd();
            }

            DebugUtils.Log("Loading Native Overlay ad with ad unit id: " + _adUnitId);
            var adRequest = CreateAdRequest();

            var options = new NativeAdOptions
            {
                AdChoicesPlacement = AdChoicesPlacement.TopRightCorner,
                MediaAspectRatio = MediaAspectRatio.Any,
            };
            // Send the request to load the ad.
            int generation = nativeGeneration;
            loadingNative = true;
            NativeOverlayAd.Load(_adUnitId, adRequest, options,
                (NativeOverlayAd ad, LoadAdError error) =>
                {
                    if (this == null || generation != nativeGeneration)
                    {
                        ad?.Destroy();
                        return;
                    }
                    loadingNative = false;
                    if (!AdsEnabled || NoAdsPurchased())
                    {
                        ad?.Destroy();
                        return;
                    }
                    if (error != null)
                    {
                        DebugUtils.LogError("Native Overlay ad failed to load an ad " +
                               " with error: " + error);
                        return;
                    }

                    // The ad should always be non-null if the error is null, but
                    // double-check to avoid a crash.
                    if (ad == null)
                    {
                        DebugUtils.LogError("Unexpected error: Native Overlay ad load event " +
                               " fired with null ad and null error.");
                        return;
                    }

                    // The operation completed successfully.
                    DebugUtils.Log("Native Overlay ad loaded with response : " +
                       ad.GetResponseInfo());
                    _nativeOverlayAd = ad;

                    // Register to ad events to extend functionality.
                    RegisterNativeOverlayEventHandlers(ad);
                });
        }

        private void RegisterNativeOverlayEventHandlers(NativeOverlayAd nativeOverlayAd)
        {
            // Raised when the ad is estimated to have earned money.
            nativeOverlayAd.OnAdPaid += (AdValue adValue) =>
            {
                DebugUtils.Log(String.Format("Native Overlay ad paid {0} {1}.",
                                       adValue.Value,
                                                          adValue.CurrencyCode));
            };

            nativeOverlayAd.OnAdImpressionRecorded += () =>
            {
                DebugUtils.Log("Native Overlay ad recorded an impression.");
            };

            nativeOverlayAd.OnAdClicked += () =>
            {
                DebugUtils.Log("Native Overlay ad was clicked.");
            };

            nativeOverlayAd.OnAdFullScreenContentOpened += () =>
            {
                DebugUtils.Log("Native Overlay ad full screen content opened.");
            };
            nativeOverlayAd.OnAdFullScreenContentClosed += () =>
            {
                DebugUtils.Log("Native Overlay ad full screen content closed.");
            };
        }

        /// <summary>
        /// Renders the ad.
        /// </summary>
        public void RenderNativeAd()
        {
            if (!AdsEnabled || NoAdsPurchased()) return;
            if (_nativeOverlayAd != null)
            {
                DebugUtils.Log("Rendering Native Overlay ad.");

                // Define a native template style with a custom style.
                var style = new NativeTemplateStyle
                {
                    TemplateId = NativeTemplateId.Medium,
                    MainBackgroundColor = Color.red,
                    CallToActionText = new NativeTemplateTextStyle
                    {
                        BackgroundColor = Color.green,
                        TextColor = Color.white,
                        FontSize = 9,
                        Style = NativeTemplateFontStyle.Bold
                    }
                };

                // Renders a native overlay ad at the default size
                // and anchored to the bottom of the screne.
                _nativeOverlayAd.RenderTemplate(style, AdPosition.Bottom);
            }
        }
        /// <summary>
        /// Shows the ad.
        /// </summary>
        public void ShowNativeAd()
        {
            if (!AdsEnabled || NoAdsPurchased()) return;
            DebugUtils.Log("Showing Native Overlay ad.");
            if (_nativeOverlayAd != null)
            {
                _nativeOverlayAd.Show();
            }
        }
        /// <summary>
        /// Hides the ad.
        /// </summary>
        public void HideNativeAd()
        {
            if (_nativeOverlayAd != null)
            {
                DebugUtils.Log("Hiding Native Overlay ad.");
                _nativeOverlayAd.Hide();
            }
        }
        /// <summary>
        /// Destroys the native overlay ad.
        /// </summary>
        public void DestroyNativeAd()
        {
            nativeGeneration++;
            loadingNative = false;
            if (_nativeOverlayAd != null)
            {
                DebugUtils.Log("Destroying native overlay ad.");
                _nativeOverlayAd.Destroy();
                _nativeOverlayAd = null;
            }
        }
        #endregion

        #region RewardedVideo AD
        public bool IsRewardedADLoaded()
        {
            return AdsEnabled && !showingReward && rewardedAd != null && rewardedAd.CanShowAd();
        }

        public void RequestRewardedAD()
        {
            if (!AdsEnabled || loadingReward || showingReward || !NetworkController.IsInternetAvailable || IsRewardedADLoaded())
                return;

#if UNITY_ANDROID
            string _adUnitId = androidRewardedAdId;
#elif UNITY_IOS
  string _adUnitId = iosRewardedAdId;
#else
   string _adUnitId = "unused";
#endif
            // Clean up the old ad before loading a new one.
            if (rewardedAd != null)
            {
                rewardedAd.Destroy();
                rewardedAd = null;
            }
            if (string.IsNullOrWhiteSpace(_adUnitId)) return;
            loadingReward = true;

            // create our request used to load the ad.
            var adRequest = new AdRequest();

            // send the request to load the ad.
            RewardedAd.Load(_adUnitId, adRequest,
                (RewardedAd ad, LoadAdError error) =>
                {
                    // if error is not null, the load request failed.
                    loadingReward = false;
                    if (this == null || !AdsEnabled)
                    {
                        ad?.Destroy();
                        return;
                    }
                    if (error != null || ad == null)
                    {
                        DebugUtils.LogError("Rewarded ad failed to load an ad " +
                                       "with error : " + error);
                        return;
                    }

                    DebugUtils.Log("Rewarded ad loaded: ");
                    rewardedAd = ad;
                    RegisterEventHandlers(rewardedAd);
                });
        }

        public void ShowRewardedAd(Action<Reward> onUserEarnedReward = null)
        {
            if (showingReward || showingInterstitial) return;
            if (!NetworkController.IsInternetAvailable)
            {
                NetworkController.ShowNoInternetScreen(NetworkActionType.RewardedAd, onUserEarnedReward);
                return;
            }
            if (!IsRewardedADLoaded())
            {
                RequestRewardedAD();
                RewardUnavailable();
                return;
            }

            // Keep reward and completion state local to this particular impression.
            var ad = rewardedAd;
            showingReward = true;
            bool finished = false;
            bool closed = false;
            bool delivered = false;
            Reward earned = null;
            void DeliverIfReady()
            {
                if (!closed || delivered || earned == null || this == null) return;
                delivered = true;
                StartCoroutine(IHandleRewardWithDelay(earned, onUserEarnedReward));
            }
            void Finish(bool failed)
            {
                if (finished || this == null) return;
                finished = true;
                showingReward = false;
                rewardedAd = null;
                ad.Destroy();
                closed = !failed;
                DeliverIfReady();
                if (failed) RewardUnavailable();
                RequestRewardedAD();
            }
            ad.OnAdFullScreenContentClosed += () => Finish(false);
            ad.OnAdFullScreenContentFailed += error =>
            {
                DebugUtils.LogError("Rewarded ad failed to open: " + error);
                Finish(true);
            };
            try
            {
                ad.Show(reward =>
                {
                    earned = reward;
                    DeliverIfReady();
                });
            }
            catch (Exception error)
            {
                DebugUtils.LogException(error);
                Finish(true);
            }
        }

        private static void RewardUnavailable()
        {
            const string message = "Video unavailable. Please try again later.";
#if UNITY_ANDROID && !UNITY_EDITOR
            using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
            if (activity == null) return;
            activity.Call("runOnUiThread", new AndroidJavaRunnable(() =>
            {
                using var unity = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var current = unity.GetStatic<AndroidJavaObject>("currentActivity");
                if (current == null) return;
                using var toast = new AndroidJavaClass("android.widget.Toast");
                using var notice = toast.CallStatic<AndroidJavaObject>("makeText", current, message, 0);
                notice.Call("show");
            }));
#else
            DebugUtils.Log(message);
#endif
        }

        private void RegisterEventHandlers(RewardedAd ad)
        {
            // Raised when the ad is estimated to have earned money.
            ad.OnAdPaid += (AdValue adValue) =>
            {
                DebugUtils.Log(String.Format("Rewarded ad paid {0} {1}.",
                    adValue.Value,
                    adValue.CurrencyCode));
            };
            // Raised when an impression is recorded for an ad.
            ad.OnAdImpressionRecorded += () =>
            {
                DebugUtils.Log("Rewarded ad recorded an impression.");
            };
            // Raised when a click is recorded for an ad.
            ad.OnAdClicked += () =>
            {
                DebugUtils.Log("Rewarded ad was clicked.");
            };
            // Raised when an ad opened full screen content.
            ad.OnAdFullScreenContentOpened += () =>
            {
                DebugUtils.Log("Rewarded ad full screen content opened.");
            };
        }

        private IEnumerator IHandleRewardWithDelay(Reward reward, Action<Reward> callback)
        {
            yield return new WaitForSecondsRealtime(0.05f);
            interstitialCounter = 0;
            skipNextInterstitial = true;
            callback?.Invoke(reward);
        }
        #endregion

        #region Interstitial AD
        public void RequestInterstitial()
        {
            if (!AllowInterstitial || loadingInterstitial || showingInterstitial ||
                !NetworkController.IsInternetAvailable || (interstitial != null && interstitial.CanShowAd()))
                return;

#if UNITY_ANDROID
            string adUnitId = androidInterstitialAdId;
#elif UNITY_IOS
		string adUnitId = iosInterstitialAdID;
#else
		string adUnitId = "unused";
#endif
            // Clean up the old ad before loading a new one.
            if (interstitial != null)
            {
                interstitial.Destroy();
                interstitial = null;
            }
            // create our request used to load the ad.
            var adRequest = CreateAdRequest();

            // send the request to load the ad.
            if (string.IsNullOrWhiteSpace(adUnitId)) return;
            loadingInterstitial = true;
            InterstitialAd.Load(adUnitId, adRequest,
                (InterstitialAd ad, LoadAdError error) =>
                {
                    // if error is not null, the load request failed.
                    loadingInterstitial = false;
                    if (this == null || !AllowInterstitial)
                    {
                        ad?.Destroy();
                        return;
                    }
                    if (error != null || ad == null)
                    {
                        DebugUtils.LogError("Interstitial load failed: " + error);
                        return;
                    }

                    interstitial = ad;
                    RegisterInterestialEventHandlers(interstitial);
                });
        }
        public void ShowInterstitialAd(Action action = null)
        {
            if (showingInterstitial) return;
            if (!AllowInterstitial || showingReward || !NetworkController.IsInternetAvailable ||
                interstitial == null || !interstitial.CanShowAd())
            {
                action?.Invoke();
                return;
            }
            var ad = interstitial;
            showingInterstitial = true;
            bool finished = false;
            void Finish()
            {
                if (finished || this == null) return;
                finished = true;
                showingInterstitial = false;
                interstitial = null;
                try { action?.Invoke(); }
                finally
                {
                    ad.Destroy();
                    if (this != null) RequestInterstitial();
                }
            }
            ad.OnAdFullScreenContentClosed += Finish;
            ad.OnAdFullScreenContentFailed += error =>
            {
                DebugUtils.LogError("Interstitial failed to open: " + error);
                Finish();
            };
            try { ad.Show(); }
            catch (Exception error)
            {
                DebugUtils.LogException(error);
                Finish();
            }
        }
        public bool ShouldShowInterstitial()
        {
            if (!adsReady || showingInterstitial || showingReward || !NetworkController.IsInternetAvailable || NoAdsPurchased())
            {
                return false;
            }

            //Check Remote COnfig
            if (!RemoteConfig.GetInstance.IsAllAdsEnabled || !RemoteConfig.GetInstance.IsInterstitialAdsEnabled)
            {
                return false;
            }
            interstitialCounter++;
            if (GameController.GetInstance.HighestCompletedLevelIndex + 1 < RemoteConfig.GetInstance.AdsStartLevel)
            {
                return false;
            }

            // Skip only once the interstitial ad, when the user watched rewarded ad.
            if (skipNextInterstitial)
            {
                skipNextInterstitial = false;
                return false;
            }

            if (interstitial == null || !interstitial.CanShowAd())
            {
                RequestInterstitial();
                return false;
            }

            if (interstitialCounter >= RemoteConfig.GetInstance.InterstitialInterval)
            {
                interstitialCounter = 0;
                return true;
            }
            return false;
        }

        private void RegisterInterestialEventHandlers(InterstitialAd interstitialAd)
        {
            // Raised when the ad is estimated to have earned money.
            interstitialAd.OnAdPaid += (AdValue adValue) =>
            {
                DebugUtils.Log(String.Format("Interstitial ad paid {0} {1}.",
                    adValue.Value,
                    adValue.CurrencyCode));
            };
            // Raised when an impression is recorded for an ad.
            interstitialAd.OnAdImpressionRecorded += () =>
            {
                DebugUtils.Log("Interstitial ad recorded an impression.");
            };
            // Raised when a click is recorded for an ad.
            interstitialAd.OnAdClicked += () =>
            {
                DebugUtils.Log("Interstitial ad was clicked.");
            };
            // Raised when an ad opened full screen content.
            interstitialAd.OnAdFullScreenContentOpened += () =>
            {
                DebugUtils.Log("Interstitial ad full screen content opened.");
            };
        }
        #endregion

        #region Banner AD
        public void RequestBanner()
        {
            if (!AllowBanner || !NetworkController.IsInternetAvailable || bannerView != null ||
                Time.unscaledTime < bannerRetryAt) return;
            bannerRetryAt = 0;
#if UNITY_ANDROID
            string _adUnitId = androidBannerAdId;
#elif UNITY_IOS
   string _adUnitId = iosBannerAdId;
#else
   string _adUnitId = "unused";
#endif
            if (string.IsNullOrWhiteSpace(_adUnitId)) return;
            bannerView = new BannerView(_adUnitId, AdSize.Banner, AdPosition.Bottom);
            BannerAddListeners();
            bannerView.Hide();
            bannerView.LoadAd(CreateAdRequest());
        }

        public void HideBanner()
        {
            bannerWanted = false;
            bannerDeferredOffline = false;
            bannerView?.Hide();
        }

        public void ShowBanner()
        {
            bannerWanted = true;
            // A short disconnect can happen entirely between availability checks.
            bannerDeferredOffline = !NetworkController.IsInternetAvailable;
            if (!AllowBanner || bannerDeferredOffline ||
                GameController.GetInstance.HighestCompletedLevelIndex + 1 < RemoteConfig.GetInstance.AdsStartLevel)
            {
                bannerView?.Hide();
                return;
            }
            if (bannerView == null) RequestBanner();
            else if (bannerLoaded) bannerView.Show();
        }

        public void DestroyBannerAd()
        {
            bannerRetryAt = 0;
            bannerLoaded = false;
            var view = bannerView;
            bannerView = null;
            if (view == null) return;
            view.OnBannerAdLoaded -= HandleOnAdLoaded;
            view.OnBannerAdLoadFailed -= HandleOnAdLoadFailed;
            view.Destroy();
        }

        private void BannerAddListeners()
        {
            if (bannerView != null)
            {
                // Raised when an ad is loaded into the banner view.
                bannerView.OnBannerAdLoaded += HandleOnAdLoaded;
                // Raised when an ad fails to load into the banner view.
                bannerView.OnBannerAdLoadFailed += HandleOnAdLoadFailed;
                // Raised when the ad is estimated to have earned money.
                bannerView.OnAdPaid += HandleOnAdPaid;
                // Raised when an impression is recorded for an ad.
                bannerView.OnAdImpressionRecorded += HandleOnAdImpressionRecorded;
                // Raised when a click is recorded for an ad.
                bannerView.OnAdClicked += HandleOnAdClick;
                // Raised when an ad opened full screen content.
                bannerView.OnAdFullScreenContentOpened += HandleOnAdFullScreenOpen;
                // Raised when the ad closed full screen content.
                bannerView.OnAdFullScreenContentClosed += HandleOnAdFullScreenClosed;
            }
        }

        private void HandleOnAdLoaded()
        {
            if (this == null || bannerView == null) return;
            bannerLoaded = true;
            if (bannerWanted) ShowBanner();
            else bannerView.Hide();
        }
        private void HandleOnAdLoadFailed(LoadAdError loadAdError)
        {
            if (this == null || bannerView == null) return;
            DebugUtils.LogError("Banner ad failed to load: " + loadAdError);
            DestroyBannerAd();
            bannerRetryAt = Time.unscaledTime + 30f;
        }
        private void HandleOnAdPaid(AdValue adValue)
        {
            DebugUtils.Log($"Banner ad paid {adValue.Value} {adValue.CurrencyCode}.");
        }
        private void HandleOnAdImpressionRecorded()
        {
            DebugUtils.Log("Banner ad impression recorded.");
        }
        private void HandleOnAdClick()
        {
            DebugUtils.Log("Banner ad clicked.");
        }
        private void HandleOnAdFullScreenOpen()
        {
            DebugUtils.Log("Banner ad opened full screen content.");
        }
        private void HandleOnAdFullScreenClosed()
        {
            DebugUtils.Log("Banner ad closed full screen content.");
        }

        #endregion
    }
}
