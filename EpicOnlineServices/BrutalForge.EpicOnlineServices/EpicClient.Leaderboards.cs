using System.Runtime.InteropServices;

namespace BrutalForge.EpicOnlineServices;

internal sealed unsafe partial class EpicClient
{
    // EOS keeps only the records of the latest rank query, so queries run one at a time and copy their rows on completion.
    private sealed class LeaderboardApi(EpicClient client) : IEpicLeaderboards
    {
        private readonly Queue<RankQuery> queued = [];
        private bool querying;

        public Task<IReadOnlyList<EpicLeaderboardEntry>> QueryRanks(string leaderboardId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(leaderboardId);
            var call = new RankQuery(client, leaderboardId);
            client.WhenSignedIn(() => { queued.Enqueue(call); Next(); }, error => call.Completion.TrySetException(error));
            return call.Completion.Task;
        }

        public Task<bool> SubmitScore(string statName, int value) => client.IngestStat(statName, value);

        private void Next()
        {
            if (querying || client.disposed || !queued.TryDequeue(out var call)) return;
            querying = true;
            client.Begin(call);
            using var text = new NativeStrings();
            var options = new Eos.QueryLeaderboardRanksOptions { ApiVersion = 2, LeaderboardId = text.Get(call.LeaderboardId), LocalUserId = client.productUser };
            Eos.EOS_Leaderboards_QueryLeaderboardRanks(client.leaderboards, &options, call.ClientData, &OnQueryRanks);
        }

        [UnmanagedCallersOnly]
        private static void OnQueryRanks(Eos.QueryLeaderboardRanksCallbackInfo* info)
        {
            try
            {
                var call = EndCall<RankQuery>(info->ClientData);
                if (call == null) return;
                var api = call.Owner.leaderboardApi;
                api.querying = false;
                try
                {
                    if (info->ResultCode == Eos.Result.Success) call.Completion.TrySetResult(call.Owner.CopyRecords());
                    else if (info->ResultCode == Eos.Result.NotFound) call.Completion.TrySetResult([]);
                    else call.Fail(info->ResultCode);
                }
                finally { api.Next(); }
            }
            catch (Exception error) { Unexpected(error); }
        }
    }

    private sealed class RankQuery(EpicClient owner, string leaderboardId) : Call(owner, "leaderboard " + leaderboardId)
    {
        public readonly string LeaderboardId = leaderboardId;
        public readonly TaskCompletionSource<IReadOnlyList<EpicLeaderboardEntry>> Completion = new();
        public override void Cancel() => Completion.TrySetCanceled();
        public override void Fail(Exception error) => Completion.TrySetException(error);
    }

    private EpicLeaderboardEntry[] CopyRecords()
    {
        var countOptions = new Eos.GetLeaderboardRecordCountOptions { ApiVersion = 1 };
        var count = Eos.EOS_Leaderboards_GetLeaderboardRecordCount(leaderboards, &countOptions);
        var rows = new List<EpicLeaderboardEntry>((int)Math.Min(count, 1000));
        for (uint i = 0; i < count; i++)
        {
            var copy = new Eos.CopyLeaderboardRecordByIndexOptions { ApiVersion = 2, LeaderboardRecordIndex = i };
            Eos.LeaderboardRecord* record;
            if (Eos.EOS_Leaderboards_CopyLeaderboardRecordByIndex(leaderboards, &copy, &record) != Eos.Result.Success) continue;
            try
            {
                var user = Eos.ProductUserIdText(record->UserId);
                rows.Add(new(user, Eos.Text(record->UserDisplayName) ?? "", (int)Math.Min(record->Rank, int.MaxValue), record->Score,
                    user.Length > 0 && user == ProductUserId));
            }
            finally { Eos.EOS_Leaderboards_LeaderboardRecord_Release(record); }
        }
        return rows.OrderBy(row => row.Rank).ToArray();
    }
}
