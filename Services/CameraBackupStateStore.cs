using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LiveDrive.Models;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Storage;
#if BACKGROUND_TASK
using CameraBackupRetryState = LiveDrive.BackgroundTasks.CameraBackupRetryState;
using CameraUploadSessionState = LiveDrive.BackgroundTasks.CameraUploadSessionState;
#endif

namespace LiveDrive.Services
{
#if BACKGROUND_TASK
    internal sealed class CameraBackupStateStore
#else
    public sealed class CameraBackupStateStore
#endif
    {
        private const string UploadedPathsSettingName = "CameraBackupUploadedPaths";
        private const string UploadedPathsFileName = "camera-backup-uploaded-paths.json";
        private const string PendingPathsFileName = "camera-backup-pending-paths.json";
        private const string PendingRetryStatesFileName = "camera-backup-pending-retries.json";
        private const string BackgroundRunLockFileName = "camera-backup-background.lock";
        private const string UploadSessionFileName = "camera-backup-upload-session.json";
        private const string DiagnosticLogFileName = "camera-backup-diagnostics.log";
        private const string DestinationFolderIdSettingName = "CameraBackupDestinationFolderId";
        private const string ScheduledBackupEnabledSettingName = "CameraBackupScheduledEnabled";
        private const string PendingScanOffsetSettingName = "CameraBackupPendingScanOffset";
        private const string LastResultSettingName = "CameraBackupLastResult";
        private const string LastScanStartedSettingName = "CameraBackupLastScanStarted";
        private const string LastBackgroundActivationSettingName = "CameraBackupLastBackgroundActivation";
        private const string LastScheduledRegistrationRepairSettingName =
            "CameraBackupLastScheduledRegistrationRepair";
        private const string ScheduledBackupEnrollmentSettingName =
            "CameraBackupEnrollmentUtc";
        private const string LastBackgroundLockStatusSettingName =
            "CameraBackupLastLockStatus";
        private const string LastBackgroundDurationMillisecondsSettingName =
            "CameraBackupLastDurationMilliseconds";
        private const string LastLargeUploadChunkMillisecondsSettingName =
            "CameraBackupLastLargeUploadChunkMilliseconds";
        private const string ToastDiagnosticSettingName = "CameraBackupToastDiagnostic";
        private const string AllowCellularSettingName = "CameraBackupAllowCellular";
        private const string TransferRecordsFileName = "camera-backup-transfers.json";
        private const string StateFilePrefix = "camera-backup-";
        private const string TemporaryFileSuffix = ".tmp";
        private const int MaximumReplaceAttempts = 3;
        private const int ReplaceRetryDelayMilliseconds = 100;
        private static readonly TimeSpan StaleTemporaryFileAge = TimeSpan.FromMinutes(10);
        private const int FileAlreadyExistsHResult = unchecked((int)0x800700B7);
        private const int MaximumUploadedPaths = 1000;
        private const int MaximumPendingPaths = 100;
        private const int MaximumDiagnosticEntries = 150;

        public bool IsScheduledBackupEnabled
        {
            get
            {
                object value;
                return ApplicationData.Current.LocalSettings.Values.TryGetValue(
                    ScheduledBackupEnabledSettingName, out value) && value is bool && (bool)value;
            }
        }

        public void SetScheduledBackupEnabled(bool enabled)
        {
            if (enabled)
            {
                ApplicationData.Current.LocalSettings.Values[ScheduledBackupEnabledSettingName] = true;
            }
            else
            {
                ApplicationData.Current.LocalSettings.Values.Remove(ScheduledBackupEnabledSettingName);
            }
        }

        public bool IsCellularBackupAllowed
        {
            get
            {
                object value;
                return ApplicationData.Current.LocalSettings.Values.TryGetValue(
                    AllowCellularSettingName, out value) && value is bool && (bool)value;
            }
        }

        public void SetCellularBackupAllowed(bool allowed)
        {
            if (allowed)
            {
                ApplicationData.Current.LocalSettings.Values[AllowCellularSettingName] = true;
            }
            else
            {
                ApplicationData.Current.LocalSettings.Values.Remove(AllowCellularSettingName);
            }
        }

        public async Task<IReadOnlyList<CameraTransferRecord>> LoadTransferRecordsAsync()
        {
            var text = await ReadStateFileAsync(TransferRecordsFileName);
            if (text == null)
            {
                return new List<CameraTransferRecord>();
            }

            try
            {
                var records = new List<CameraTransferRecord>();
                foreach (var value in JsonArray.Parse(text))
                {
                    var json = value.GetObject();
                    Guid transferId;
                    DateTimeOffset startedUtc;
                    var filePath = json.GetNamedString("filePath", string.Empty);
                    if (string.IsNullOrEmpty(filePath) ||
                        !Guid.TryParse(json.GetNamedString("transferId", string.Empty), out transferId) ||
                        !DateTimeOffset.TryParse(json.GetNamedString("startedUtc", string.Empty), out startedUtc))
                    {
                        continue;
                    }

                    records.Add(new CameraTransferRecord
                    {
                        TransferId = transferId,
                        FilePath = filePath,
                        FileSize = (ulong)json.GetNamedNumber("fileSize", 0),
                        StartedUtc = startedUtc
                    });
                }
                return records;
            }
            catch (Exception exception)
            {
                await DiscardCorruptStateFileAsync(TransferRecordsFileName, exception);
                return new List<CameraTransferRecord>();
            }
        }

        public async Task SaveTransferRecordsAsync(IEnumerable<CameraTransferRecord> records)
        {
            var values = new JsonArray();
            foreach (var record in records.Where(record => record != null && !string.IsNullOrEmpty(record.FilePath)))
            {
                var json = new JsonObject();
                json.SetNamedValue("transferId", JsonValue.CreateStringValue(record.TransferId.ToString()));
                json.SetNamedValue("filePath", JsonValue.CreateStringValue(record.FilePath));
                json.SetNamedValue("fileSize", JsonValue.CreateNumberValue(record.FileSize));
                json.SetNamedValue("startedUtc", JsonValue.CreateStringValue(record.StartedUtc.ToString("o")));
                values.Add(json);
            }
            await WriteStateFileAsync(TransferRecordsFileName, values.Stringify());
        }

        public bool EnsureScheduledBackupEnrollment(DateTimeOffset timestamp)
        {
            if (GetScheduledBackupEnrollment().HasValue)
            {
                return false;
            }

            ApplicationData.Current.LocalSettings.Values[ScheduledBackupEnrollmentSettingName] =
                timestamp.ToUniversalTime().ToString("o");
            return true;
        }

        public DateTimeOffset? GetScheduledBackupEnrollment()
        {
            return GetTimestampSetting(ScheduledBackupEnrollmentSettingName);
        }

        public async Task<IReadOnlyList<string>> LoadUploadedPathsAsync()
        {
            return await LoadPathsAsync(UploadedPathsSettingName, UploadedPathsFileName);
        }

        public async Task<bool> HasUploadedAsync(string path)
        {
            return (await LoadUploadedPathsAsync()).Contains(path);
        }

        public async Task MarkUploadedAsync(string path)
        {
            var paths = (await LoadUploadedPathsAsync()).ToList();
            paths.Remove(path);
            paths.Insert(0, path);
            if (paths.Count > MaximumUploadedPaths)
            {
                paths.RemoveRange(MaximumUploadedPaths, paths.Count - MaximumUploadedPaths);
            }

            var values = new JsonArray();
            foreach (var uploadedPath in paths)
            {
                values.Add(JsonValue.CreateStringValue(uploadedPath));
            }
            await WriteStateFileAsync(UploadedPathsFileName, values.Stringify());
            ApplicationData.Current.LocalSettings.Values.Remove(UploadedPathsSettingName);
        }

        public Task<IReadOnlyList<string>> LoadPendingPathsAsync()
        {
            return LoadPathsAsync(null, PendingPathsFileName);
        }

        public async Task SavePendingPathsAsync(IEnumerable<string> paths)
        {
            var distinctPaths = paths
                .Where(path => !string.IsNullOrEmpty(path))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(MaximumPendingPaths)
                .ToList();
            var values = new JsonArray();
            foreach (var path in distinctPaths)
            {
                values.Add(JsonValue.CreateStringValue(path));
            }
            await WriteStateFileAsync(PendingPathsFileName, values.Stringify());
        }

        public async Task<IReadOnlyList<CameraBackupRetryState>> LoadPendingRetryStatesAsync()
        {
            var text = await ReadStateFileAsync(PendingRetryStatesFileName);
            if (text == null)
            {
                return new List<CameraBackupRetryState>();
            }

            try
            {
                var states = new List<CameraBackupRetryState>();
                foreach (var value in JsonArray.Parse(text))
                {
                    var json = value.GetObject();
                    var filePath = json.GetNamedString("filePath", string.Empty);
                    DateTimeOffset nextRetryUtc;
                    if (string.IsNullOrEmpty(filePath) ||
                        !DateTimeOffset.TryParse(
                            json.GetNamedString("nextRetryUtc", string.Empty), out nextRetryUtc))
                    {
                        continue;
                    }

                    states.Add(new CameraBackupRetryState
                    {
                        FilePath = filePath,
                        UnavailableCount = Math.Max(0, (int)json.GetNamedNumber("unavailableCount", 0)),
                        NextRetryUtc = nextRetryUtc
                    });
                }
                return states;
            }
            catch (Exception exception)
            {
                await DiscardCorruptStateFileAsync(PendingRetryStatesFileName, exception);
                return new List<CameraBackupRetryState>();
            }
        }

        public async Task SavePendingRetryStatesAsync(IEnumerable<CameraBackupRetryState> states)
        {
            var distinctStates = states
                .Where(state => state != null && !string.IsNullOrEmpty(state.FilePath))
                .GroupBy(state => state.FilePath, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .Take(MaximumPendingPaths)
                .ToList();
            var values = new JsonArray();
            foreach (var state in distinctStates)
            {
                var json = new JsonObject();
                json.SetNamedValue("filePath", JsonValue.CreateStringValue(state.FilePath));
                json.SetNamedValue("unavailableCount", JsonValue.CreateNumberValue(state.UnavailableCount));
                json.SetNamedValue("nextRetryUtc", JsonValue.CreateStringValue(state.NextRetryUtc.ToString("o")));
                values.Add(json);
            }
            await WriteStateFileAsync(PendingRetryStatesFileName, values.Stringify());
        }

        public async Task ClearPendingRetryStatesAsync()
        {
            try
            {
                await (await ApplicationData.Current.LocalFolder.GetFileAsync(
                    PendingRetryStatesFileName)).DeleteAsync();
            }
            catch (FileNotFoundException)
            {
            }
        }

        public async Task<bool> RemovePendingPathAsync(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }

            var pendingPaths = (await LoadPendingPathsAsync()).ToList();
            var removed = pendingPaths.RemoveAll(candidate =>
                string.Equals(candidate, path, StringComparison.OrdinalIgnoreCase)) > 0;
            if (!removed)
            {
                return false;
            }

            await SavePendingPathsAsync(pendingPaths);
            return true;
        }

        public string GetDestinationFolderId()
        {
            object value;
            return ApplicationData.Current.LocalSettings.Values.TryGetValue(
                DestinationFolderIdSettingName, out value) ? value as string : string.Empty;
        }

        public void SaveDestinationFolderId(string folderId)
        {
            ApplicationData.Current.LocalSettings.Values[DestinationFolderIdSettingName] = folderId;
        }

        public uint GetPendingScanOffset()
        {
            object value;
            if (!ApplicationData.Current.LocalSettings.Values.TryGetValue(PendingScanOffsetSettingName, out value))
            {
                return 0;
            }

            return value is uint ? (uint)value : 0;
        }

        public void SavePendingScanOffset(uint offset)
        {
            ApplicationData.Current.LocalSettings.Values[PendingScanOffsetSettingName] = offset;
        }

        public async Task<bool> TryAcquireBackgroundRunLockAsync()
        {
            try
            {
                await ApplicationData.Current.LocalFolder.CreateFileAsync(
                    BackgroundRunLockFileName, CreationCollisionOption.FailIfExists);
                return true;
            }
            catch (Exception exception) when (IsFileAlreadyExists(exception))
            {
                try
                {
                    var existingLock = await ApplicationData.Current.LocalFolder.GetFileAsync(BackgroundRunLockFileName);
                    var properties = await existingLock.GetBasicPropertiesAsync();
                    if (DateTimeOffset.Now - properties.DateModified > TimeSpan.FromMinutes(30))
                    {
                        await existingLock.DeleteAsync();
                        await ApplicationData.Current.LocalFolder.CreateFileAsync(
                            BackgroundRunLockFileName, CreationCollisionOption.FailIfExists);
                        return true;
                    }
                }
                catch (FileNotFoundException)
                {
                }
                catch (Exception lockException) when (IsFileAlreadyExists(lockException))
                {
                }
                return false;
            }
        }

        public async Task ReleaseBackgroundRunLockAsync()
        {
            try
            {
                await DeleteTemporaryStateFilesAsync(StaleTemporaryFileAge);
            }
            catch (Exception)
            {
            }
            try
            {
                await (await ApplicationData.Current.LocalFolder.GetFileAsync(BackgroundRunLockFileName)).DeleteAsync();
            }
            catch (FileNotFoundException)
            {
            }
        }

        public async Task<CameraUploadSessionState> LoadUploadSessionAsync()
        {
            var text = await ReadStateFileAsync(UploadSessionFileName);
            if (text == null)
            {
                return null;
            }

            try
            {
                var json = JsonObject.Parse(text);
                return new CameraUploadSessionState
                {
                    FilePath = json.GetNamedString("filePath", string.Empty),
                    DestinationFolderId = json.GetNamedString("destinationFolderId", string.Empty),
                    FileSize = (ulong)json.GetNamedNumber("fileSize", 0),
                    FileModifiedUtc = json.GetNamedString("fileModifiedUtc", string.Empty),
                    UploadUrl = json.GetNamedString("uploadUrl", string.Empty),
                    NextOffset = (long)json.GetNamedNumber("nextOffset", 0)
                };
            }
            catch (Exception exception)
            {
                await DiscardCorruptStateFileAsync(UploadSessionFileName, exception);
                return null;
            }
        }

        public async Task SaveUploadSessionAsync(CameraUploadSessionState session)
        {
            var json = new JsonObject();
            json.SetNamedValue("filePath", JsonValue.CreateStringValue(session.FilePath ?? string.Empty));
            json.SetNamedValue("destinationFolderId", JsonValue.CreateStringValue(session.DestinationFolderId ?? string.Empty));
            json.SetNamedValue("fileSize", JsonValue.CreateNumberValue(session.FileSize));
            json.SetNamedValue("fileModifiedUtc", JsonValue.CreateStringValue(session.FileModifiedUtc ?? string.Empty));
            json.SetNamedValue("uploadUrl", JsonValue.CreateStringValue(session.UploadUrl ?? string.Empty));
            json.SetNamedValue("nextOffset", JsonValue.CreateNumberValue(session.NextOffset));
            await WriteStateFileAsync(UploadSessionFileName, json.Stringify());
        }

        public async Task ClearUploadSessionAsync()
        {
            try
            {
                await (await ApplicationData.Current.LocalFolder.GetFileAsync(UploadSessionFileName)).DeleteAsync();
            }
            catch (FileNotFoundException)
            {
            }
        }

        public async Task<IReadOnlyList<string>> LoadDiagnosticsAsync()
        {
            try
            {
                var file = await ApplicationData.Current.LocalFolder.GetFileAsync(DiagnosticLogFileName);
                return (await FileIO.ReadLinesAsync(file)).ToList();
            }
            catch (FileNotFoundException)
            {
                return new List<string>();
            }
        }

        public async Task AppendDiagnosticAsync(string eventName, string detail = null)
        {
            var entries = (await LoadDiagnosticsAsync()).ToList();
            var entry = DateTimeOffset.Now.ToString("o") + " | " + eventName;
            if (!string.IsNullOrEmpty(detail))
            {
                entry += " | " + SanitizeDiagnosticDetail(detail);
            }
            entries.Add(entry);
            if (entries.Count > MaximumDiagnosticEntries)
            {
                entries.RemoveRange(0, entries.Count - MaximumDiagnosticEntries);
            }

            await WriteStateFileAsync(DiagnosticLogFileName, string.Join("\r\n", entries));
        }

        public async Task ClearDiagnosticsAsync()
        {
            try
            {
                await (await ApplicationData.Current.LocalFolder.GetFileAsync(DiagnosticLogFileName)).DeleteAsync();
            }
            catch (FileNotFoundException)
            {
            }
        }

        public void SaveLastResult(string result)
        {
            ApplicationData.Current.LocalSettings.Values[LastResultSettingName] = result;
        }

        public string GetLastResult()
        {
            object value;
            return ApplicationData.Current.LocalSettings.Values.TryGetValue(LastResultSettingName, out value)
                ? value as string
                : string.Empty;
        }

        public void SaveLastScanStarted(DateTimeOffset timestamp)
        {
            ApplicationData.Current.LocalSettings.Values[LastScanStartedSettingName] = timestamp.ToString("o");
        }

        public DateTimeOffset? GetLastScanStarted()
        {
            object value;
            DateTimeOffset timestamp;
            return ApplicationData.Current.LocalSettings.Values.TryGetValue(LastScanStartedSettingName, out value) &&
                DateTimeOffset.TryParse(value as string, out timestamp)
                ? timestamp
                : (DateTimeOffset?)null;
        }

        public void SaveLastBackgroundActivation(DateTimeOffset timestamp)
        {
            ApplicationData.Current.LocalSettings.Values[LastBackgroundActivationSettingName] = timestamp.ToString("o");
        }

        public DateTimeOffset? GetLastBackgroundActivation()
        {
            return GetTimestampSetting(LastBackgroundActivationSettingName);
        }

        public void SaveLastScheduledRegistrationRepair(DateTimeOffset timestamp)
        {
            ApplicationData.Current.LocalSettings.Values[LastScheduledRegistrationRepairSettingName] =
                timestamp.ToString("o");
        }

        public DateTimeOffset? GetLastScheduledRegistrationRepair()
        {
            return GetTimestampSetting(LastScheduledRegistrationRepairSettingName);
        }

        public void SaveLastBackgroundLockStatus(string status)
        {
            ApplicationData.Current.LocalSettings.Values[LastBackgroundLockStatusSettingName] = status;
        }

        public string GetLastBackgroundLockStatus()
        {
            return GetStringSetting(LastBackgroundLockStatusSettingName);
        }

        public void SaveLastBackgroundDuration(TimeSpan duration)
        {
            ApplicationData.Current.LocalSettings.Values[LastBackgroundDurationMillisecondsSettingName] =
                duration.TotalMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        public TimeSpan? GetLastBackgroundDuration()
        {
            return GetDurationSetting(LastBackgroundDurationMillisecondsSettingName);
        }

        public void SaveLastLargeUploadChunkDuration(TimeSpan duration)
        {
            ApplicationData.Current.LocalSettings.Values[LastLargeUploadChunkMillisecondsSettingName] =
                duration.TotalMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        public TimeSpan? GetLastLargeUploadChunkDuration()
        {
            return GetDurationSetting(LastLargeUploadChunkMillisecondsSettingName);
        }

        public void SaveToastDiagnostic(string result)
        {
            ApplicationData.Current.LocalSettings.Values[ToastDiagnosticSettingName] = result;
        }

        public string GetToastDiagnostic()
        {
            object value;
            return ApplicationData.Current.LocalSettings.Values.TryGetValue(ToastDiagnosticSettingName, out value)
                ? value as string
                : string.Empty;
        }

        public async Task ClearAsync()
        {
            ApplicationData.Current.LocalSettings.Values.Remove(UploadedPathsSettingName);
            ApplicationData.Current.LocalSettings.Values.Remove(LastResultSettingName);
            ApplicationData.Current.LocalSettings.Values.Remove(LastScanStartedSettingName);
            ApplicationData.Current.LocalSettings.Values.Remove(ToastDiagnosticSettingName);
            ApplicationData.Current.LocalSettings.Values.Remove(DestinationFolderIdSettingName);
            ApplicationData.Current.LocalSettings.Values.Remove(ScheduledBackupEnabledSettingName);
            ApplicationData.Current.LocalSettings.Values.Remove(LastBackgroundActivationSettingName);
            ApplicationData.Current.LocalSettings.Values.Remove(LastScheduledRegistrationRepairSettingName);
            ApplicationData.Current.LocalSettings.Values.Remove(ScheduledBackupEnrollmentSettingName);
            ApplicationData.Current.LocalSettings.Values.Remove(LastBackgroundLockStatusSettingName);
            ApplicationData.Current.LocalSettings.Values.Remove(LastBackgroundDurationMillisecondsSettingName);
            ApplicationData.Current.LocalSettings.Values.Remove(LastLargeUploadChunkMillisecondsSettingName);
            ApplicationData.Current.LocalSettings.Values.Remove(PendingScanOffsetSettingName);
            ApplicationData.Current.LocalSettings.Values.Remove(AllowCellularSettingName);
            await ClearDiagnosticsAsync();
            try
            {
                await (await ApplicationData.Current.LocalFolder.GetFileAsync(TransferRecordsFileName)).DeleteAsync();
            }
            catch (FileNotFoundException)
            {
            }
            try
            {
                await (await ApplicationData.Current.LocalFolder.GetFileAsync(UploadedPathsFileName)).DeleteAsync();
            }
            catch (FileNotFoundException)
            {
            }
            await ClearUploadSessionAsync();
            try
            {
                await (await ApplicationData.Current.LocalFolder.GetFileAsync(PendingPathsFileName)).DeleteAsync();
            }
            catch (FileNotFoundException)
            {
            }
            await ClearPendingRetryStatesAsync();
            await DeleteTemporaryStateFilesAsync(TimeSpan.Zero);
            try
            {
                await (await ApplicationData.Current.LocalFolder.GetFileAsync(BackgroundRunLockFileName)).DeleteAsync();
            }
            catch (FileNotFoundException)
            {
            }
        }

        private async Task<IReadOnlyList<string>> LoadPathsAsync(
            string settingName, string fileName)
        {
            object value;
            if (!string.IsNullOrEmpty(settingName) &&
                ApplicationData.Current.LocalSettings.Values.TryGetValue(settingName, out value) &&
                !string.IsNullOrEmpty(value as string))
            {
                try
                {
                    return ParsePaths(value as string);
                }
                catch (Exception exception)
                {
                    ApplicationData.Current.LocalSettings.Values.Remove(settingName);
                    await AppendDiagnosticAsync(
                        "Discarded unreadable backup state", settingName + ": " + exception.Message);
                }
            }

            var text = await ReadStateFileAsync(fileName);
            if (text == null)
            {
                return new List<string>();
            }

            try
            {
                return ParsePaths(text);
            }
            catch (Exception exception)
            {
                await DiscardCorruptStateFileAsync(fileName, exception);
                return new List<string>();
            }
        }

        private static List<string> ParsePaths(string json)
        {
            return JsonArray.Parse(json).Select(entry => entry.GetString()).ToList();
        }

        private static async Task<string> ReadStateFileAsync(string fileName)
        {
            try
            {
                var file = await ApplicationData.Current.LocalFolder.GetFileAsync(fileName);
                return await FileIO.ReadTextAsync(file);
            }
            catch (FileNotFoundException)
            {
                return null;
            }
        }

        // Writes go to a uniquely named temporary file that then replaces the target in a single
        // rename, so a background task suspended or killed mid-save cannot leave a truncated file.
        private static async Task WriteStateFileAsync(string fileName, string contents)
        {
            var folder = ApplicationData.Current.LocalFolder;
            var temporaryFile = await folder.CreateFileAsync(
                fileName + "." + Guid.NewGuid().ToString("N") + TemporaryFileSuffix,
                CreationCollisionOption.FailIfExists);
            try
            {
                await FileIO.WriteTextAsync(temporaryFile, contents);
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        await temporaryFile.RenameAsync(fileName, NameCollisionOption.ReplaceExisting);
                        return;
                    }
                    catch (Exception) when (attempt < MaximumReplaceAttempts)
                    {
                        // The target can be briefly open for reading by the app or background task.
                        await Task.Delay(ReplaceRetryDelayMilliseconds);
                    }
                }
            }
            catch (Exception)
            {
                try
                {
                    await temporaryFile.DeleteAsync();
                }
                catch (Exception)
                {
                }
                throw;
            }
        }

        private async Task DiscardCorruptStateFileAsync(string fileName, Exception exception)
        {
            try
            {
                await (await ApplicationData.Current.LocalFolder.GetFileAsync(fileName)).DeleteAsync();
            }
            catch (Exception)
            {
            }
            try
            {
                await AppendDiagnosticAsync(
                    "Discarded unreadable backup state", fileName + ": " + exception.Message);
            }
            catch (Exception)
            {
            }
        }

        private static async Task DeleteTemporaryStateFilesAsync(TimeSpan minimumAge)
        {
            foreach (var file in await ApplicationData.Current.LocalFolder.GetFilesAsync())
            {
                if (!file.Name.StartsWith(StateFilePrefix, StringComparison.OrdinalIgnoreCase) ||
                    !file.Name.EndsWith(TemporaryFileSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    // Skip recent files; another process may still be writing and renaming them.
                    if (minimumAge > TimeSpan.Zero &&
                        DateTimeOffset.Now - (await file.GetBasicPropertiesAsync()).DateModified < minimumAge)
                    {
                        continue;
                    }
                    await file.DeleteAsync();
                }
                catch (Exception)
                {
                }
            }
        }

        private static string SanitizeDiagnosticDetail(string detail)
        {
            const int MaximumLength = 240;
            var sanitized = detail.Replace("\r", " ").Replace("\n", " ");
            if (sanitized.Length > MaximumLength)
            {
                sanitized = sanitized.Substring(0, MaximumLength) + "…";
            }
            return sanitized;
        }

        private static string GetStringSetting(string settingName)
        {
            object value;
            return ApplicationData.Current.LocalSettings.Values.TryGetValue(settingName, out value)
                ? value as string
                : string.Empty;
        }

        private static DateTimeOffset? GetTimestampSetting(string settingName)
        {
            DateTimeOffset timestamp;
            return DateTimeOffset.TryParse(GetStringSetting(settingName), out timestamp)
                ? timestamp
                : (DateTimeOffset?)null;
        }

        private static TimeSpan? GetDurationSetting(string settingName)
        {
            double milliseconds;
            return double.TryParse(
                GetStringSetting(settingName),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out milliseconds)
                ? TimeSpan.FromMilliseconds(milliseconds)
                : (TimeSpan?)null;
        }

        private static bool IsFileAlreadyExists(Exception exception)
        {
            return exception.HResult == FileAlreadyExistsHResult;
        }
    }
}
