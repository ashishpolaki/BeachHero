using GooglePlayGames;
using GooglePlayGames.BasicApi;
using GooglePlayGames.BasicApi.SavedGame;
using System;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;

namespace BeachHero
{
    public class PlayGamesController : SingleTon<PlayGamesController>
    {
        [Header("Google Play Games Settings")]
        [SerializeField] private string leaderboardID;
        [SerializeField] private bool debugLogEnabled = false;

        private const string fileName = "BeachHeroSaveFile";
        private const float AUTH_TIMEOUT = 5f;
        private const float SIGNIN_TIMEOUT = 10f;
        private const int CloudTimeoutMs = 10000;
        private const float RetryDelaySeconds = 10f;

        private Task activeSync;
        private bool syncRequested;
        private bool wasOffline;
        private bool recovering;
        private float retryAt = float.PositiveInfinity;
        private string lastCloudJson;
        private Task scoreSubmission;
        private bool openingLeaderboard;
        private string leaderboardPlayer;
        private int submittedTotal;
        private float scoreRetryAt = float.PositiveInfinity;

        #region Properties
        // Reading Instance constructs the Android client and starts the native SDK.
        public bool IsAuthenticated => NetworkController.IsInternetAvailable && PlayGamesPlatform.Instance.IsAuthenticated();
        public string UserId => IsAuthenticated ? PlayGamesPlatform.Instance.GetUserId() : string.Empty;
        public string DisplayName => IsAuthenticated ? PlayGamesPlatform.Instance.GetUserDisplayName() : string.Empty;
        #endregion

        #region Initialization & Authentication
        public void InitializeGPGS()
        {
            TryInitializeGPGS();
        }

        private bool TryInitializeGPGS()
        {
            if (!NetworkController.IsInternetAvailable) return false;
            PlayGamesPlatform.DebugLogEnabled = debugLogEnabled;
            PlayGamesPlatform.Activate();
            DebugUtils.Log("[PlayGamesController] GPGS Initialized.");
            return true;
        }

        /// <summary>
        /// Async silent authentication for game startup / auto-login.
        /// Authenticates silently AND automatically loads + merges cloud save data before returning.
        /// </summary>
        public async Task<bool> AutoAuthenticateAsync()
        {
            if (!TryInitializeGPGS()) return false;

            bool isAuthDone = false;
            bool isAuthSuccess = false;

            if (IsAuthenticated)
            {
                isAuthSuccess = true;
                isAuthDone = true;
            }
            else
            {
                PlayGamesPlatform.Instance.Authenticate(status =>
                {
                    isAuthSuccess = (status == SignInStatus.Success);
                    if (isAuthSuccess)
                    {
                        DebugUtils.Log($"[PlayGamesController] Auto-Auth Successful: {DisplayName} ({UserId})");
                    }
                    else
                    {
                        DebugUtils.LogWarning($"[PlayGamesController] Silent Authentication Failed/Not Signed In: {status}");
                    }
                    isAuthDone = true;
                });
            }

            // Timeout for authentication (Max 5 Seconds)
            float authTimer = 0f;
            while (!isAuthDone && authTimer < AUTH_TIMEOUT)
            {
                await Task.Yield();
                authTimer += Time.unscaledDeltaTime;
            }

            if (!isAuthDone)
            {
                DebugUtils.LogWarning("[PlayGamesController] Auto-Auth timed out after 5 seconds.");
                retryAt = Time.unscaledTime + RetryDelaySeconds;
                return false;
            }

            if (isAuthSuccess)
            {
                await LoadDataFromCloud();
            }
            else
            {
                retryAt = Time.unscaledTime + RetryDelaySeconds;
            }
            return isAuthSuccess;
        }

        public async void SignInASync(Action<bool> onComplete = null)
        {
            if (!TryInitializeGPGS())
            {
                onComplete?.Invoke(false);
                return;
            }
            bool isAuthSuccess = false;
            bool isAuthDone = false;

            if (IsAuthenticated)
            {
                isAuthSuccess = true;
                isAuthDone = true;
            }
            else
            {
                PlayGamesPlatform.Instance.ManuallyAuthenticate(status =>
                {
                    isAuthSuccess = (status == SignInStatus.Success);
                    if (isAuthSuccess)
                    {
                        DebugUtils.Log($"[PlayGamesController] Sign-in Successful: {DisplayName} ({UserId})");
                    }
                    else
                    {
                        DebugUtils.LogWarning($"[PlayGamesController] Sign-in Failed: {status}");
                    }
                    isAuthDone = true;
                });
            }

            // Timeout for interactive sign-in (Max 10 Seconds)
            float signinTimer = 0f;

            while (!isAuthDone && signinTimer < SIGNIN_TIMEOUT)
            {
                await Task.Yield();
                signinTimer += Time.unscaledDeltaTime;
            }

            if (!isAuthDone)
            {
                DebugUtils.LogWarning("[PlayGamesController] Sign-in timed out.");
                isAuthSuccess = false;
                onComplete?.Invoke(isAuthSuccess);
                return;
            }

            if (isAuthSuccess)
            {
                SaveSystem.SaveInt(StringUtils.AUTH_LOGIN_TYPE, 1);
                await LoadDataFromCloud();
            }

            onComplete?.Invoke(isAuthSuccess);
        }
        #endregion

        #region Leaderboards
        public void SubmitScore()
        {
            _ = SyncLeaderboard();
        }

        private Task SyncLeaderboard()
        {
            if (!IsAuthenticated || SaveSystem.CurrentData == null) return Task.CompletedTask;
            if (string.IsNullOrEmpty(leaderboardID))
            {
                DebugUtils.LogError("[PlayGamesController] Leaderboard ID missing.");
                return Task.CompletedTask;
            }
            string player = UserId;
            if (leaderboardPlayer != player)
            {
                leaderboardPlayer = player;
                submittedTotal = 0;
            }
            if (SaveSystem.CurrentData.totalScore <= submittedTotal) return Task.CompletedTask;
            return scoreSubmission ??= ReportLatestTotal(player);
        }

        private async Task ReportLatestTotal(string player)
        {
            await Task.Yield();
            try
            {
                while (IsAuthenticated && UserId == player && SaveSystem.CurrentData.totalScore > submittedTotal)
                {
                    int total = SaveSystem.CurrentData.totalScore;
                    var response = new TaskCompletionSource<bool>();
                    PlayGamesPlatform.Instance.ReportScore(total, leaderboardID, ok => response.TrySetResult(ok));
                    if (await Task.WhenAny(response.Task, Task.Delay(CloudTimeoutMs)) != response.Task)
                    {
                        scoreRetryAt = Time.unscaledTime + RetryDelaySeconds;
                        DebugUtils.LogWarning($"[PlayGamesController] No leaderboard callback within {CloudTimeoutMs / 1000}s for {leaderboardID}, score {total}. Will retry.");
                        return;
                    }
                    if (!await response.Task)
                    {
                        // The Android client logs the native failure or cancellation reason.
                        scoreRetryAt = Time.unscaledTime + RetryDelaySeconds;
                        return;
                    }
                    if (UserId != player) break;
                    submittedTotal = total;
                    DebugUtils.Log($"[PlayGamesController] Leaderboard accepted total {total}.");
                }
            }
            catch (Exception ex)
            {
                scoreRetryAt = Time.unscaledTime + RetryDelaySeconds;
                DebugUtils.LogWarning($"[PlayGamesController] Exception submitting to {leaderboardID}: {ex}");
            }
            finally
            {
                scoreSubmission = null;
                if (leaderboardPlayer != player) SubmitScore();
            }
        }

        public async void ShowLeaderboardUI()
        {
            if (!NetworkController.IsInternetAvailable)
            {
                DebugUtils.LogWarning("[PlayGamesController] No internet connection available. Showing NoInternet screen.");
                NetworkController.ShowNoInternetScreen(NetworkActionType.Leaderboard);
                return;
            }

            if (string.IsNullOrEmpty(leaderboardID))
            {
                DebugUtils.LogError("[PlayGamesController] Leaderboard ID not set in Inspector");
                return;
            }

            if (!IsAuthenticated)
            {
                DebugUtils.LogWarning("[PlayGamesController] User not authenticated. ");
                return;
            }

            if (openingLeaderboard) return;
            openingLeaderboard = true;
            try
            {
                await SyncLeaderboard();
                if (IsAuthenticated) PlayGamesPlatform.Instance.ShowLeaderboardUI(leaderboardID);
            }
            finally
            {
                openingLeaderboard = false;
            }
        }
        #endregion

        #region Save & Load
        private void Update()
        {
            if (!NetworkController.IsInternetAvailable)
            {
                wasOffline = true;
                return;
            }

            if (wasOffline)
            {
                wasOffline = false;
                lastCloudJson = null;
                retryAt = Time.unscaledTime;
            }

            if (Time.unscaledTime >= scoreRetryAt)
            {
                scoreRetryAt = float.PositiveInfinity;
                SubmitScore();
            }

            if (recovering || activeSync != null || Time.unscaledTime < retryAt) return;
            retryAt = float.PositiveInfinity;
            if (SaveSystem.LoadInt(StringUtils.AUTH_LOGIN_TYPE, 0) == 1)
                RecoverCloudSession();
        }

        private async void RecoverCloudSession()
        {
            recovering = true;
            try
            {
                if (IsAuthenticated)
                    await RequestSync();
                else
                    await AutoAuthenticateAsync();
            }
            catch (Exception ex)
            {
                DebugUtils.LogWarning($"[PlayGamesController] Reconnect deferred: {ex.Message}");
                retryAt = Time.unscaledTime + RetryDelaySeconds;
            }
            finally
            {
                recovering = false;
            }
        }

        public void SaveDataInCloud()
        {
            if (!NetworkController.IsInternetAvailable)
            {
                wasOffline = true;
                return;
            }
            if (SaveSystem.LoadInt(StringUtils.AUTH_LOGIN_TYPE, 0) != 1) return;
            if (!IsAuthenticated)
            {
                retryAt = Time.unscaledTime + RetryDelaySeconds;
                return;
            }
            _ = RequestSync();
        }

        public async Task<GameData> LoadDataFromCloud()
        {
            if (IsAuthenticated)
            {
                lastCloudJson = null;
                await RequestSync();
            }
            return SaveSystem.CurrentData;
        }

        private Task RequestSync()
        {
            syncRequested = true;
            return activeSync ??= SyncPendingChanges();
        }

        private async Task SyncPendingChanges()
        {
            // Publish activeSync before running SDK callbacks or accepting another save.
            await Task.Yield();
            try
            {
                while (syncRequested)
                {
                    if (!IsAuthenticated)
                    {
                        retryAt = Time.unscaledTime + RetryDelaySeconds;
                        return;
                    }
                    syncRequested = false;
                    await SyncSnapshot();
                    retryAt = float.PositiveInfinity;
                }
            }
            catch (Exception ex)
            {
                DebugUtils.LogWarning($"[PlayGamesController] Sync deferred: {ex.Message}");
                retryAt = Time.unscaledTime + RetryDelaySeconds;
            }
            finally
            {
                activeSync = null;
                SubmitScore();
            }
        }

        private async Task SyncSnapshot()
        {
            var client = PlayGamesPlatform.Instance.SavedGame;
            var metadata = await CloudOperation<ISavedGameMetadata>(done =>
                client.OpenWithManualConflictResolution(fileName, DataSource.ReadNetworkOnly, true,
                    MergeConflict, done));
            var bytes = await CloudOperation<byte[]>(done => client.ReadBinaryData(metadata, done));
            string cloudJson = Encoding.UTF8.GetString(bytes);

            // An unchanged snapshot is our own previous write. Merging it on every
            // purchase would refund coins and consumed power-ups during online play.
            if (cloudJson.Length > 0 && cloudJson != lastCloudJson)
            {
                SaveSystem.MergeAndSaveWithCloudData(ParseSnapshot(cloudJson));
            }

            string localJson = SaveSystem.CurrentData.ToJson();
            await CloudOperation<ISavedGameMetadata>(done => client.CommitUpdate(metadata,
                SnapshotUpdate(), Encoding.UTF8.GetBytes(localJson), done));
            lastCloudJson = localJson;
            DebugUtils.Log("Data saved successfully to cloud");
        }

        private static SavedGameMetadataUpdate SnapshotUpdate()
        {
            return new SavedGameMetadataUpdate.Builder()
                .WithUpdatedDescription("Saved at " + DateTime.UtcNow.ToString("O")).Build();
        }

        private static GameData ParseSnapshot(string json)
        {
            return JsonUtility.FromJson<GameData>(json)
                ?? throw new FormatException("Invalid cloud save");
        }

        private static void MergeConflict(IConflictResolver resolver, ISavedGameMetadata original,
            byte[] originalData, ISavedGameMetadata other, byte[] otherData)
        {
            if (originalData.Length == 0 || otherData.Length == 0)
            {
                resolver.ChooseMetadata(originalData.Length == 0 ? other : original);
                return;
            }
            var merged = ParseSnapshot(Encoding.UTF8.GetString(originalData));
            merged.MergeWithCloudData(ParseSnapshot(Encoding.UTF8.GetString(otherData)));
            resolver.ResolveConflict(original, SnapshotUpdate(), Encoding.UTF8.GetBytes(merged.ToJson()));
        }

        private static async Task<T> CloudOperation<T>(Action<Action<SavedGameRequestStatus, T>> start)
        {
            var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            start((status, value) =>
            {
                if (status == SavedGameRequestStatus.Success)
                    completion.TrySetResult(value);
                else
                    completion.TrySetException(new InvalidOperationException(status.ToString()));
            });
            if (await Task.WhenAny(completion.Task, Task.Delay(CloudTimeoutMs)) != completion.Task)
                throw new TimeoutException("Saved game operation timed out");
            return await completion.Task;
        }
        #endregion
    }
}
