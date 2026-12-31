using System;
using System.Diagnostics;
using WordCatcher.Core.Enums;
using WordCatcher.Core.Interfaces;
using WordCatcher.Core.Models;

namespace WordCatcher.App.Services;

internal static class AnkiSaveFeedback
{
    internal static string Notify(SyncJob job, bool enabled, IAnkiSyncQueue queue)
    {
        var notificationFailed = false;
        if (job.Status == SyncStatus.Pending || job is { Status: SyncStatus.Retryable, NextAttemptAtUtc: not null })
        {
            try { queue.Enqueue(job.Id); }
            catch (Exception ex)
            {
                // A committed database job is still saved even if the in-memory wake-up fails.
                notificationFailed = true;
                Debug.WriteLine($"Could not notify Anki queue ({ex.GetType().Name}).");
            }
        }

        if (!enabled)
            return string.Empty;
        if (notificationFailed)
            return "Anki：同步任务已保存，暂未通知后台。可在「同步状态」查看。";
        return job.Status switch
        {
            SyncStatus.Synced => "Anki：已同步",
            SyncStatus.Syncing => "Anki：正在同步",
            SyncStatus.Retryable when job.NextAttemptAtUtc != null => "Anki：稍后自动重试",
            SyncStatus.Failed or SyncStatus.Retryable => "Anki：同步未完成，可在「同步状态」重试",
            _ => "Anki：待同步"
        };
    }
}
