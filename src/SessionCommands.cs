using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CloseResult = PetitPlanetFpsUnlocker.FpsUnlockerEngine.CloseResult;
using Snapshot = PetitPlanetFpsUnlocker.FpsUnlockerEngine.EngineStateSnapshot;

namespace PetitPlanetFpsUnlocker
{
    // All methods start on the front end dispatcher. Worker continuations check the captured generation.
    internal sealed class SessionCommands : IDisposable
    {
        internal static readonly int[] Presets = { 60, 90, 120, 240, 360, 480 };

        // Validate the raw draft first. Only the single step may stop at a bound.
        internal static bool TryStep(string text, int delta, out int target)
        {
            return NativeCore.pp_session_try_step(NativeCore.ToUtf8Null(text ?? string.Empty), delta, out target) == NativeCore.PP_OK;
        }
        private readonly FpsUnlockerEngine _engine;
        private readonly AppConfig _config;
        private readonly DiscoveryWindow _discovery = new DiscoveryWindow();
        private readonly object _cancelLock = new object();
        internal readonly List<FpsUnlockerEngine> ExtraEngines = new List<FpsUnlockerEngine>();
        internal Action<int, FpsUnlockerEngine> ExtraEngineCreated = null;
        internal Action<FpsUnlockerEngine> ExtraEngineRemoving = null;
        internal Action<bool> StopCompleted = null;
        private readonly Dictionary<FpsUnlockerEngine, long> _suppressedAutoQuit = new Dictionary<FpsUnlockerEngine, long>();
        private CancellationTokenSource _cancelSource = new CancellationTokenSource();
        private bool _disposed;
        private int _discoveryEpoch;
        private bool _discovering, _scanning, _isLaunching, _manualDiscovery;
        internal Func<bool> Closed = null, Active = null;
        internal Func<string> PathText = null, Arguments = null;
        internal Action<string,bool,bool> Status = null;
        internal Action<EngineState> Refresh = null;
        internal Action Pause = null, Save = null, Hide = null, Restore = null;
        internal Func<bool> Commit = null, CanSubmit = null;
        internal Action Changed = null;
        internal bool Closing { get; private set; }
        internal bool Stopping { get; private set; }
        internal bool Busy { get { return _isLaunching || _manualDiscovery || _scanning || Stopping || Closing; } }
        internal bool Pending { get { return _isLaunching || _scanning || _discovering; } }
        private void NotifyChanged() { if (!ClosedUi && Changed != null) Changed(); }

        private bool stopAttempted;
        private bool rollbackUnconfirmed;
        private string shutdownRecovery;
        private string stopDetails;
        private string stopSummary;
        private const int ShutdownBudgetMs=7000;

        internal enum StopRowStatus { Stopped, GenerationChanged, Unknown, CleanupPending, DisplayRestoreFailed, Skipped }

        // Pure classification of one row after a generation-bound stop attempt. Read failure and
        // generation change always win; an untouched newer generation is never reported as stopped.
        internal static StopRowStatus ClassifyStopRow(in Snapshot after, long generation,
            bool readFailed, bool cleanupIncomplete, bool displayRecoveryFailed)
        {
            if (readFailed) return StopRowStatus.Unknown;
            if (generation <= 0 || after.SessionGeneration != generation) return StopRowStatus.GenerationChanged;
            if (cleanupIncomplete || IsOccupied(in after) || after.State == EngineState.MonitoringError)
                return StopRowStatus.CleanupPending;
            if (displayRecoveryFailed) return StopRowStatus.DisplayRestoreFailed;
            return StopRowStatus.Stopped;
        }

        internal static string DescribeStopRow(int number, StopRowStatus status, uint restore)
        {
            string restoreText = Localization.T(restore == 1 ? "前台目标已核验" : restore == 2 ? "无法安全恢复帧率" : "帧率未核验");
            return status switch
            {
                StopRowStatus.Stopped => Label(number) + Localization.T("已停止管理，游戏将继续运行。") + " · " + restoreText,
                StopRowStatus.GenerationChanged => Label(number) + Localization.T("会话已换代，未执行停止，未操作新会话。"),
                StopRowStatus.Unknown => Label(number) + Localization.T("状态读取失败，未执行停止。"),
                StopRowStatus.Skipped => "",
                StopRowStatus.CleanupPending => Label(number) + Localization.T("后台清理尚未完成，当前会话仍占用。"),
                StopRowStatus.DisplayRestoreFailed => Label(number) + Localization.T("已停止管理，但显示恢复失败，请核对显示设置。") + " · " + restoreText,
                _ => Label(number) + Localization.T("会话已换代，未执行停止，未操作新会话。")
            };
        }

        internal static string DescribeStopSummary(StopRowStatus[] statuses)
        {
            int stopped = 0, changed = 0, unknown = 0, pending = 0, display = 0;
            foreach (var s in statuses)
            {
                switch (s)
                {
                    case StopRowStatus.Stopped: stopped++; break;
                    case StopRowStatus.GenerationChanged: changed++; break;
                    case StopRowStatus.Unknown: unknown++; break;
                    case StopRowStatus.CleanupPending: pending++; break;
                    case StopRowStatus.DisplayRestoreFailed: display++; break;
                    case StopRowStatus.Skipped: break;
                }
            }
            var parts = new List<string>();
            if (stopped > 0) parts.Add(string.Format(Localization.T("已停止管理 {0} 个"), stopped));
            if (changed > 0) parts.Add(string.Format(Localization.T("代次变化 {0} 个"), changed));
            if (unknown > 0) parts.Add(string.Format(Localization.T("状态未知 {0} 个"), unknown));
            if (pending > 0) parts.Add(string.Format(Localization.T("后台清理未完 {0} 个"), pending));
            if (display > 0) parts.Add(string.Format(Localization.T("显示恢复失败 {0} 个"), display));
            return parts.Count == 0 ? Localization.T("没有需要停止的实例。") : string.Join("；", parts) + "。";
        }

        private bool StopForExit()
        {
            if (AppLifetime.Offline && !stopAttempted)
            {
                stopAttempted = true;
                switch (Environment.GetEnvironmentVariable("PP_UI_STOP"))
                {
                    case "timeout": return false;
                    case "throw": throw new InvalidOperationException("模拟清理异常");
                }
            }
            var engines=new List<FpsUnlockerEngine>{_engine};
            engines.AddRange(ExtraEngines);
            int count=engines.Count;
            var details=new string[count];
            var problems=new string[count];
            var statuses=new StopRowStatus[count];
            var relevant=new bool[count];
            var unresolved=new bool[count];
            var tasks=engines.ConvertAll(engine=>Task.Factory.StartNew(()=>{
                int i=engines.IndexOf(engine);
                Snapshot before;
                try { before=engine.CaptureStatus(); }
                catch(Exception ex)
                {
                    unresolved[i]=true;
                    statuses[i]=StopRowStatus.Unknown;
                    details[i]=DescribeStopRow(i+1,StopRowStatus.Unknown,0);
                    problems[i]=ex.Message;
                    DiagLogger.LogException("Session","BatchStopCapture",ex);
                    return;
                }
                long generation=before.SessionGeneration;
                bool occupied=IsOccupied(in before);
                relevant[i]=occupied;
                if(!occupied) { statuses[i]=StopRowStatus.Skipped; return; }
                bool stopped=true, matched=true;
                string warning=null;
                try
                {
                    if(before.State==EngineState.MonitoringError && !HasLiveSession(in before))
                    {
                        // Keep the game running; generation-bound native call refuses newer sessions.
                        stopped=engine.EndFailedManagement(generation,out _);
                    }
                    else
                    {
                        stopped=engine.StopMonitoring(generation,out warning,out matched);
                    }
                }
                catch(Exception ex)
                {
                    stopped=false;
                    warning=ex.Message;
                    DiagLogger.LogException("Session","BatchStop",ex);
                }
                Snapshot after=before;
                bool readFailed=false;
                try { after=engine.CaptureStatus(); }
                catch(Exception ex)
                {
                    readFailed=true;
                    warning=ex.Message;
                    DiagLogger.LogException("Session","BatchStopFinal",ex);
                }
                bool displayFailed=!readFailed && after.SessionGeneration==generation && engine.HasRecoveryFailure(generation);
                uint restore=0;
                if(!readFailed && after.SessionGeneration==generation)
                {
                    try { restore=engine.Restoration(generation); } catch(NativeStateReadException){ readFailed=true; }
                }
                bool cleanupIncomplete=!matched || !stopped;
                var status=ClassifyStopRow(in after,generation,readFailed,cleanupIncomplete,displayFailed);
                // Re-check occupancy when native matched but a concurrent state change left the row occupied.
                if(status==StopRowStatus.Stopped && IsOccupied(in after)) status=StopRowStatus.CleanupPending;
                statuses[i]=status;
                details[i]=DescribeStopRow(i+1,status,restore);
                if(!string.IsNullOrEmpty(warning)) problems[i]=warning;
                else if(displayFailed) problems[i]=Localization.T("显示恢复失败，请核对显示设置。");
            },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default));
            try { Task.WhenAll(tasks).GetAwaiter().GetResult(); }
            catch(Exception ex)
            {
                // Individual rows catch their own failures; defensive fallback keeps other results visible.
                DiagLogger.LogException("Session","BatchStopJoin",ex);
                for(int i=0;i<count;i++)
                {
                    if(statuses[i]==StopRowStatus.Stopped)
                    {
                        try { if(IsOccupied(engines[i].CaptureStatus())) statuses[i]=StopRowStatus.CleanupPending; }
                        catch(Exception rowEx){ statuses[i]=StopRowStatus.Unknown; DiagLogger.LogException("Session","BatchStopRecheck",rowEx); }
                    }
                }
            }
            bool ok=true;
            for(int i=0;i<count;i++)
            {
                if((relevant[i] || unresolved[i]) &&
                   statuses[i] is not (StopRowStatus.Stopped or StopRowStatus.Skipped)) ok=false;
            }
            shutdownRecovery=string.Join("\n",Array.FindAll(problems,s=>!string.IsNullOrEmpty(s)));
            stopDetails=string.Join("\n",Array.FindAll(details,s=>!string.IsNullOrEmpty(s)));
            stopSummary=DescribeStopSummary(statuses);
            return ok;
        }

        internal async Task<bool> ShutdownAsync(bool disposeAfterStop = true)
        {
            if (Closing || Stopping) return false;
            Closing = true;
            try
            {
                Cancel();
                NotifyChanged();
                if (!await UiContract.DrainAsync(() => Stopping || Pending, ShutdownBudgetMs))
                {
                    UpdateStatus("取消操作超时，仍在等待清理。请稍后再次退出。", true, false);
                    Closing = false;
                    NotifyChanged();
                    return false;
                }
                if (rollbackUnconfirmed)
                {
                    rollbackUnconfirmed = false;
                    Closing = false;
                    NotifyChanged();
                    return false;
                }
                if (!await Task.Run(() => StopForExit()))
                {
                    UpdateStatus("停止超时，后台清理尚未完成。请稍后再次退出。", true, false);
                    Closing = false;
                    NotifyChanged();
                    return false;
                }
                if(!string.IsNullOrEmpty(stopDetails)) DiagLogger.LogWarning("Session",stopDetails);
                if(!string.IsNullOrEmpty(shutdownRecovery) && !Confirm(Localization.T("退出程序"),shutdownRecovery+"\n"+Localization.T("保留恢复记录并退出？")))
                {
                    Closing=false; NotifyChanged(); return false;
                }
                // Lite raises FormClosed while GameExited is still observable, then disposes the stopped engine.
                if (disposeAfterStop) await Task.Run(() => _engine.Dispose());
                return true;
            }
            catch (Exception ex)
            {
                Closing = false;
                UpdateStatus(ex.Message, true, false);
                NotifyChanged();
                return false;
            }
        }
        internal Action<string> Installed = null;
        internal Action<string,string> Notify = null;
        internal Func<string,string,bool> Confirm = null;
        private bool ClosedUi { get { return Closed(); } }
        internal SessionCommands(AppConfig config, FpsUnlockerEngine engine) { _config=config; _engine=engine; }
        internal FpsUnlockerEngine EngineAt(int index) => index == 0 ? _engine : ExtraEngines[index - 1];
        internal int InstanceCount => 1 + ExtraEngines.Count;

        internal static bool HasLiveSession(in Snapshot s) => s.IsRunning ||
            s.State is EngineState.Launching or EngineState.Initializing or EngineState.Monitoring;
        internal static bool HasLiveSession(FpsUnlockerEngine engine) => HasLiveSession(engine.CaptureStatus());
        internal static bool IsOccupied(in Snapshot s) => HasLiveSession(s) || s.State == EngineState.MonitoringError;

        internal bool AnyLiveSession()
        {
            for (int i = 0; i < InstanceCount; i++)
                if (HasLiveSession(EngineAt(i))) return true;
            return false;
        }

        internal bool AnyOccupied()
        {
            for (int i = 0; i < InstanceCount; i++)
                if (IsOccupied(EngineAt(i).CaptureStatus())) return true;
            return false;
        }

        internal bool HasTrackedErrors()
        {
            for (int i = 0; i < InstanceCount; i++)
                if (EngineAt(i).State == EngineState.MonitoringError) return true;
            return false;
        }

        internal void SuppressAutoQuit(FpsUnlockerEngine engine, long generation)
        {
            if (engine != null && generation > 0) _suppressedAutoQuit[engine] = generation;
        }

        internal bool IsAutoQuitSuppressed(FpsUnlockerEngine engine, long generation) =>
            engine != null && _suppressedAutoQuit.TryGetValue(engine, out long suppressed) && suppressed == generation;

        internal bool HasConfirmedDeferredAutoCloseExit(
            IReadOnlyList<(FpsUnlockerEngine Engine, long Generation)> deferred,
            bool multiInstance, int desiredCount = 10)
        {
            if (deferred == null || deferred.Count == 0) return false;
            int limit = multiInstance ? Math.Clamp(desiredCount, 1, 10) : 1;
            bool matched = false;
            // A retired engine cannot initiate a quit. Until detached it can still veto one.
            for (int i = 0; i < InstanceCount; i++)
            {
                var engine = EngineAt(i);
                var s = engine.CaptureStatus();
                if (IsOccupied(in s) || s.State is EngineState.Disposed or EngineState.Disposing ||
                    engine.HasRecoveryFailure(s.SessionGeneration))
                    return false;
                if (i >= limit || s.SessionGeneration <= 0 || s.State != EngineState.GameExited || !s.CloseAfterExit ||
                    IsAutoQuitSuppressed(engine, s.SessionGeneration))
                    continue;
                for (int j = 0; j < deferred.Count; j++)
                {
                    if (ReferenceEquals(deferred[j].Engine, engine) &&
                        deferred[j].Generation == s.SessionGeneration)
                    {
                        matched = true;
                        break;
                    }
                }
            }
            return matched;
        }

        // Safely dispose trailing idle extra engines above desiredTotal without ever touching
        // occupied, waiting, stopping, disposing, or callback-active objects.
        internal int TrimIdleExtraEngines(int desiredTotal, Func<FpsUnlockerEngine, bool> canDispose = null)
        {
            if (_disposed || Busy || Pending || Stopping || Closing) return 0;
            int desiredExtra = Math.Max(0, Math.Clamp(desiredTotal, 1, 10) - 1);
            int removed = 0;
            for (int i = ExtraEngines.Count - 1; i >= desiredExtra; i--)
            {
                var extra = ExtraEngines[i];
                var snap = extra.CaptureStatus();
                if (IsOccupied(in snap) || snap.State == EngineState.Disposing)
                    break;
                if (canDispose != null && !canDispose(extra))
                    break;
                ExtraEngines.RemoveAt(i);
                _suppressedAutoQuit.Remove(extra);
                ExtraEngineRemoving?.Invoke(extra);
                try { extra.Dispose(); }
                catch (Exception ex) { DiagLogger.LogException("Session", "TrimExtraEngine", ex); }
                removed++;
            }
            return removed;
        }

        internal bool EndFailedManagement(int index)
        {
            if (Busy || Pending || (uint)index >= InstanceCount || !EngineAt(index).EndFailedManagement(out var key))
                return false;
            if (index == 0) _discovery.Stop(key);
            NotifyChanged();
            return true;
        }

        internal struct CloseSummary
        {
            internal int Confirmed, Failed, Pending, Requested;
            internal bool AllConfirmed => Confirmed > 0 && Failed == 0 && Pending == 0;
            internal void Add(CloseResult result)
            {
                switch (result)
                {
                    case CloseResult.Confirmed: Confirmed++; break;
                    case CloseResult.Failed: Failed++; break;
                    default:
                        Pending++;
                        if (result == CloseResult.Requested) Requested++;
                        break;
                }
            }
            internal string Describe() => string.Format(Localization.T("已确认退出 {0} 个，关闭失败 {1} 个，待确认 {2} 个（其中已请求 {3} 个）。未处理归属不明的进程。"),
                Confirmed, Failed, Pending, Requested);
        }

        internal readonly record struct OwnedSession(FpsUnlockerEngine Engine, long Generation,int Number=1);
        internal static bool Verified(Snapshot s,long generation) =>
            generation>0 && s.SessionGeneration==generation && s.State==EngineState.Monitoring && s.EffectiveFps>0;
        internal static string Classify(Snapshot s,long generation) =>
            s.SessionGeneration!=generation || generation<=0 ? "状态待确认" :
            Verified(s,generation) ? "保留运行" : s.State==EngineState.GameExited ? "已回收" : "未完成核验";
        internal static CloseSummary FinalStates(List<OwnedSession> batch,List<OwnedSession> incomplete,
            CloseResult[] outcomes,string[] rows,Func<OwnedSession,Snapshot> read)
        {
            CloseSummary summary=default;
            foreach(var s in batch){
                int j=incomplete.IndexOf(s);
                string state;
                try { state=Classify(read(s),s.Generation); }
                catch(NativeStateReadException){ state="状态待确认"; }
                if(state=="状态待确认") summary.Add(CloseResult.Unknown);
                else if(j>=0){
                    if(state=="已回收") summary.Add(CloseResult.Confirmed);
                    else {
                        summary.Add(outcomes[j]==CloseResult.Confirmed?CloseResult.Unknown:outcomes[j]);
                        state="未完成核验，回收待确认";
                    }
                }
                else if(state=="已回收") state="自行退出";
                else if(state!="保留运行") summary.Add(CloseResult.Unknown);
                rows[s.Number-1]=state;
            }
            return summary;
        }
        internal static string Label(int n)=>string.Format(Localization.T("实例 {0}："),n);
        internal static string[] Plan(int count,int attempted,bool cancelled) {
            var rows=new string[count];
            Array.Fill(rows,"未尝试");
            if(attempted>=0 && attempted<count) rows[attempted]=cancelled?"已取消":"启动失败";
            return rows;
        }
        internal static string DescribeRows(string[] rows) {
            var lines=new string[rows.Length];
            for(int i=0;i<rows.Length;i++) lines[i]=Label(i+1)+Localization.T(rows[i]);
            return string.Join("\n",lines);
        }
        internal static Task<CloseResult[]> CloseTogether(List<OwnedSession> sessions,Func<OwnedSession,CloseResult> close) =>
            Task.WhenAll(sessions.ConvertAll(s=>Task.Factory.StartNew(()=>{
                try{return close(s);}
                catch(Exception ex){DiagLogger.LogException("Session","Close",ex);return CloseResult.Unknown;}
            },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default)));
        internal static bool MayAskForce(CloseResult result,Snapshot s,long generation) =>
            result==CloseResult.Requested && generation>0 && s.SessionGeneration==generation && IsOccupied(s);


        internal static CloseSummary Settle(List<OwnedSession> sessions, Func<OwnedSession, CloseResult> close)
        {
            CloseSummary summary = default;
            foreach (var session in sessions)
            {
                try { summary.Add(close(session)); }
                catch (Exception ex)
                {
                    summary.Add(CloseResult.Unknown);
                    DiagLogger.LogException("Session", "Close", ex);
                }
            }
            return summary;
        }

        internal Task<CloseSummary> CloseInstanceAsync(int index) =>
            (uint)index >= InstanceCount ? Task.FromResult(default(CloseSummary)) : CloseAsync(index);
        internal Task<CloseSummary> CloseInstancesAsync() => CloseAsync(null);

        private async Task<CloseSummary> CloseAsync(int? index)
        {
            if (Busy || Pending || _disposed) return default;
            Stopping = true;
            bool closeSucceeded = false;
            try
            {
                NotifyChanged();
                var sessions = new List<OwnedSession>();
                for (int i = 0; i < InstanceCount; i++)
                {
                    if (index.HasValue && index.Value != i) continue;
                    var engine = EngineAt(i);
                    var s = engine.CaptureStatus();
                    if (IsOccupied(s)) sessions.Add(new(engine, s.SessionGeneration,i+1));
                }
                if (sessions.Count==0) return default;
                if (!index.HasValue && !Confirm(Localization.T("关闭全部实例"),
                    string.Format(Localization.T("请求关闭本工具启动的全部 {0} 个实例？"),sessions.Count))) return default;
                var normal=await CloseTogether(sessions,s=>s.Engine.CloseSession(s.Generation));
                CloseSummary summary=default;
                var report=new List<string>();
                for(int j=0;j<sessions.Count;j++)
                {
                    var s=sessions[j];
                    int number=s.Number;
                    var outcome=normal[j];
                    bool cancelled=false;
                    if(outcome==CloseResult.Requested)
                    {
                        bool force=false;
                        try{
                            var snap=s.Engine.CaptureStatus();
                            if(snap.SessionGeneration!=s.Generation) outcome=CloseResult.Unknown;
                            else if(snap.State==EngineState.GameExited) outcome=CloseResult.Confirmed;
                            else if(!ClosedUi && !Closing && MayAskForce(outcome,snap,s.Generation)){
                                force=Confirm(Localization.T("强制结束"),string.Format(Localization.T("实例 {0} 未退出。强制结束可能丢失未保存的内容，确定继续？"),number));
                                if(force) outcome=await Task.Run(()=>s.Engine.CloseSession(s.Generation,true));
                                else cancelled=true;
                            }else outcome=CloseResult.Unknown;
                        }catch(NativeStateReadException){outcome=CloseResult.Unknown;}
                        finally {if(!force)s.Engine.DeclineForce(s.Generation);}
                    }
                    summary.Add(outcome);
                    report.Add(Label(number)+Localization.T(cancelled?"已取消强制结束":outcome switch {
                        CloseResult.Confirmed=>"已退出。",CloseResult.Failed=>"关闭未送达或未完成",_=>"状态待确认"}));
                }
                if(report.Count!=0 && !ClosedUi) Notify(Localization.T("关闭游戏"),string.Join("\n",report));
                closeSucceeded = summary.Failed == 0 && summary.Pending == 0;
                return summary;
            }
            finally
            {
                CompleteStop(closeSucceeded);
            }
        }

        private void EnsureEngines(int total, AppConfig defaults)
        {
            while (1 + ExtraEngines.Count < total)
            {
                var extra = new FpsUnlockerEngine
                {
                    Options = defaults,
                    TargetFps = AppConfig.ClampFps(defaults.TargetFps)
                };
                ExtraEngines.Add(extra);
                ExtraEngineCreated?.Invoke(ExtraEngines.Count, extra);
            }
        }
        internal readonly bool[] PendingApply = new bool[10];
        internal bool ApplySaved(int first,int end) =>
            ApplySaved(first,end,PendingApply,i=>{
                if(i<InstanceCount) EngineAt(i).TargetFps=_config.TargetFor(i,_config.TargetFps);
            });

        internal static bool ApplySaved(int first,int end,bool[] pending,Action<int> write)
        {
            bool ok=true;
            for(int i=first;i<end;i++){
                try { write(i); pending[i]=false; }
                catch(NativeStateReadException ex){
                    pending[i]=true;
                    ok=false;
                    DiagLogger.LogException("Session","ApplySaved",ex);
                }
            }
            return ok;
        }

        internal void SyncTargets()
        {
            int global=_config.TargetFps;
            var values=new int[InstanceCount];
            var prior=new int[values.Length];
            for(int i=0;i<values.Length;i++){
                values[i]=_config.TargetFor(i,global);
                prior[i]=EngineAt(i).TargetFps;
            }
            ApplyTargets(values,prior,(i,n)=>EngineAt(i).TargetFps=n);
            Array.Clear(PendingApply);
        }
        internal static void ApplyTargets(int[] values,int[] prior,Action<int,int> write){
            int i=0;
            try{for(;i<values.Length;i++) write(i,values[i]);}
            catch {
                for(int j=i-1;j>=0;j--){
                    try{write(j,prior[j]);}catch(NativeStateReadException ex){DiagLogger.LogException("Session","RestoreTarget",ex);}
                }
                throw;
            }
        }

        internal bool CommitLaunch() => Commit() && (CanSubmit == null || CanSubmit());

        internal void CompleteStop(bool success)
        {
            Stopping = false;
            if (!ClosedUi) StopCompleted?.Invoke(success);
            NotifyChanged();
        }

        internal async Task StopAllAsync()
        {
            if (Busy || Pending || _disposed) return;
            Stopping=true;
            bool success=false;
            try {
                NotifyChanged();
                bool stopped=await Task.Run(StopForExit);
                success=stopped && string.IsNullOrEmpty(shutdownRecovery);
                if(!ClosedUi && !string.IsNullOrEmpty(stopDetails)) Notify(Localization.T("停止管理"),stopDetails);
                if(!success)
                {
                    string summary=string.IsNullOrEmpty(stopSummary)?Localization.T("仍有实例未停止，游戏将继续运行。"):stopSummary;
                    if(!string.IsNullOrEmpty(shutdownRecovery)) summary+="\n"+shutdownRecovery;
                    UpdateStatus(summary,true,false);
                }
                else if(!ClosedUi) UpdateStatus("已停止管理，游戏将继续运行。",false,false);
            }
            finally { CompleteStop(success); }
        }
        internal bool SetTarget(int value)
        {
            int target = AppConfig.ClampFps(value);
            if (target == _config.TargetFps) return false;
            int previous=_config.TargetFps;
            _config.TargetFps=target;
            try{SyncTargets();}catch{_config.TargetFps=previous;throw;}
            return true;
        }

        internal void Cancel()
        {
            Interlocked.Increment(ref _discoveryEpoch);
            CancellationTokenSource old;
            lock (_cancelLock)
            {
                old = _cancelSource;
                _cancelSource = _disposed ? null : new CancellationTokenSource();
            }
            if (old != null)
            {
                try { old.Cancel(); } catch { }
                old.Dispose();
            }
        }

        public void Dispose()
        {
            Interlocked.Increment(ref _discoveryEpoch);
            CancellationTokenSource old;
            lock (_cancelLock)
            {
                if (_disposed) return;
                _disposed = true;
                old = _cancelSource;
                _cancelSource = null;
            }
            if (old != null)
            {
                try { old.Cancel(); } catch { }
                old.Dispose();
            }
            foreach (var extra in ExtraEngines)
            {
                try { ExtraEngineRemoving?.Invoke(extra); }
                catch(Exception ex){DiagLogger.LogException("Session","Detach",ex);}
                try { extra.Dispose(); } catch(Exception ex){DiagLogger.LogException("Session","Dispose",ex);}
            }
            ExtraEngines.Clear();
            _suppressedAutoQuit.Clear();
        }

        private CancellationToken CurrentCancelToken()
        {
            lock (_cancelLock) return _cancelSource?.Token ?? new CancellationToken(true);
        }
        internal void Reset(bool explicitToggle) { _discovery.Reset(explicitToggle); }
        internal Action<Func<string>,bool,bool> DynamicStatus = null;

        private void UpdateDynamicStatus(Func<string> provider, bool error, bool warning)
        {
            if (DynamicStatus != null) DynamicStatus(provider, error, warning);
            else UpdateStatus(provider(), error, warning);
        }

        // Capture values, not the mutable launch loop, session list or engine handles.
        internal static Func<string> LaunchProgress(int index, int count) =>
            () => string.Format(Localization.T("正在启动多开实例 {0}/{1}…"), index, count);

        internal static Func<string> RollbackStatus(string cause, CloseSummary summary) =>
            () => Localization.T(cause) + (summary.Confirmed+summary.Failed+summary.Pending==0?"":" "+summary.Describe());

        private void UpdateStatus(string message, bool isError, bool isWarning)
        {
            Status(DiagLogger.RedactSensitivePaths(message), isError, isWarning);
        }
        internal static string DescribeEngine(string path, out int severity)
        {
            var pathUtf8 = NativeCore.ToUtf8Null(path ?? string.Empty);
            int sev = 2;
            int st = NativeCore.CallUtf8((byte[] b, uint c, out uint l) =>
                NativeCore.pp_describe_engine(pathUtf8, out sev, b, c, out l), out string res, 1024);
            severity = sev;
            return st == NativeCore.PP_OK ? res : "引擎信息：读取失败。";
        }

        internal static string ApplyOptions(AppConfig config, string id, int mode, bool custom,
            int width, int height, int hz, bool desktop, int priority, bool close, bool lower, int background)
        {
            var errBuf = new byte[1024];
            int st = NativeCore.pp_config_apply_options(
                config.Handle,
                NativeCore.ToUtf8Null(id),
                mode,
                custom ? 1u : 0u,
                width,
                height,
                hz,
                desktop ? 1u : 0u,
                priority,
                close ? 1u : 0u,
                lower ? 1u : 0u,
                background,
                errBuf, (uint)errBuf.Length, out uint errLen);
            if (st == NativeCore.PP_OK) return null;
            return errLen > 0 ? NativeCore.DecodeUtf8(errBuf, errLen) : "设置超出允许范围。";
        }

        internal async void Toggle()
        {
            if (AppLifetime.Offline || Closing || Stopping) return;
            if (Pending)
            {
                if (_discovering && !_manualDiscovery)
                {
                    UpdateStatus("自动检查正在进行，请稍后操作。", false, true);
                    return;
                }
                Cancel();
                UpdateStatus("已请求取消，等待当前操作结束。", false, true);
                return;
            }
            if (_engine.State == EngineState.MonitoringError)
            {
                string key;
                if (!_engine.EndFailedManagement(out key))
                {
                    UpdateStatus("会话尚未完成清理，请稍后重试。", true, false);
                    return;
                }
                _discovery.Stop(key);
                if (key == null) Pause();
                Interlocked.Increment(ref _discoveryEpoch);
                Refresh(_engine.State);
                UpdateStatus("已结束本次管理，游戏是否退出尚未确认。", false, true);
            }
            else if (_engine.IsRunning)
            {
                _discovery.Stop(_engine.ActiveGameKey);
                Stopping = true;
                bool stopped = false;
                string recoveryFailure = null;
                try
                {
                    NotifyChanged();
                    UpdateStatus("正在停止管理…", false, false);
                    stopped = await Task.Run(() => _engine.StopMonitoring(out recoveryFailure));
                    if (!ClosedUi)
                    {
                        if (!stopped)
                            UpdateStatus("停止超时，请等待现有会话清理。", true, false);
                        else if (!string.IsNullOrEmpty(recoveryFailure))
                            UpdateStatus("已停止管理，游戏将继续运行。\n" + recoveryFailure, false, true);
                        else
                            UpdateStatus("已停止管理，游戏将继续运行。", false, false);
                    }
                }
                catch (Exception ex) { if (!ClosedUi) UpdateStatus(ex.Message, true, false); }
                finally
                {
                    CompleteStop(stopped && string.IsNullOrEmpty(recoveryFailure));
                }
            }
            else Manual();
        }
        private async void Manual() { await DiscoverAsync(true,false,GameDiscovery.FindSingle,GameDiscovery.InspectModule); }

        internal async Task ScanAsync(bool initial, Func<string> find = null)
        {
            if (AppLifetime.Offline || Closing || Stopping) return;
            if (_scanning || _discovering || _isLaunching || AnyLiveSession() || ClosedUi) return;
            _scanning = true; NotifyChanged();
            int epoch = _discoveryEpoch;
            string input = PathText();
            try
            {
                string path = await Task.Run(delegate
                {
                    string selected, error;
                    if (initial && FpsUnlockerEngine.ValidateGameExecutablePath(input, out selected, out error)) return "";
                    return (find ?? GameDiscovery.FindInstallation)();
                });
                if (ClosedUi || epoch != _discoveryEpoch || input != PathText() || path == "" || AnyLiveSession()) return;
                Installed(path);
            }
            catch (Exception ex) { if (!ClosedUi) UpdateStatus(ex.Message, true, false); }
            finally { _scanning = false; NotifyChanged(); }
        }

        internal delegate GameCandidate FindCandidate(out string error, out ModuleResult failure);

        internal async Task DiscoverAsync(bool manual, bool startup, FindCandidate find, Func<GameCandidate, ModuleResult> inspect)
        {
            if (AppLifetime.Offline || Closing || Stopping) return;
            if (ClosedUi || !Active() || _scanning || _discovering || _isLaunching || _config.UnlockMultiInstance || AnyLiveSession() || _engine.State == EngineState.MonitoringError ||
                (!manual && !startup && !_config.AutoAttach)) return;
            _discovering = true;
            _manualDiscovery = manual;
            if (manual) NotifyChanged();
            try
            {
                int epoch = _discoveryEpoch;
                using var request = _config.Snapshot();
                string path = PathText();
                string error = null;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                ModuleResult failure = new ModuleResult();
                GameCandidate game = await Task.Run(() => find(out error, out failure));
                if (ClosedUi || epoch != _discoveryEpoch || !Active() || AnyLiveSession()) return;
                if (game == null)
                {
                    _discovery.BeginObservation(null);
                    if (failure.State != ModuleState.Unknown)
                    {
                        bool pause = _config.AutoAttach;
                        if (pause) Pause();
                        failure.Log(manual ? "Attach" : "AutoAttach", "Discovery", watch.ElapsedMilliseconds,
                            0, "Unknown", pause ? "Paused" : "Rejected");
                        if (pause) error += " 自动发现已暂停，请手动重新开启。";
                    }
                    if (error != null || manual) UpdateStatus(error ?? "未找到运行中的游戏。", error != null, false);
                    return;
                }
                if (!manual && _discovery.Ignored(game)) return;
                if (request.WindowMode == WindowMode.Exclusive)
                {
                    _discovery.Handled(game);
                    UpdateStatus("接管不支持独占全屏，请先在显示设置中更改模式。", false, true);
                    return;
                }
                if (startup && !_config.AutoAttach)
                {
                    if (!Confirm("接管游戏", "游戏已启动，是否接管？ PID " + game.Pid)) return;
                    manual = true;
                }
                if (!manual)
                {
                    var decision = _discovery.BeginObservation(game);
                    ModuleResult probe = new ModuleResult();
                    if (decision == DiscoveryWindow.Decision.Attach)
                    {
                        probe = await Task.Run(() => inspect(game));
                        if (ClosedUi || epoch != _discoveryEpoch || !Active() || !_config.AutoAttach) return;
                        if (probe.State == ModuleState.Absent) decision = _discovery.WaitForModule(game);
                    }
                    if (decision == DiscoveryWindow.Decision.Attach && probe.State != ModuleState.Found)
                    {
                        _discovery.Handled(game);
                        probe.Log("AutoAttach", "Discovery", watch.ElapsedMilliseconds, 0, "Unknown", "Rejected");
                        UpdateStatus(probe.Message, true, false);
                        return;
                    }
                    switch (decision)
                    {
                        case DiscoveryWindow.Decision.Attach:
                            break;
                        case DiscoveryWindow.Decision.Debounce:
                            UpdateStatus("发现游戏 PID " + game.Pid + "，即将验证并接管。可取消自动接管。", false, false);
                            return;
                        case DiscoveryWindow.Decision.WaitForModule:
                            UpdateStatus("正在等待 PID " + game.Pid + " 加载 UnityPlayer.dll…", false, false);
                            return;
                        case DiscoveryWindow.Decision.Timeout:
                            UpdateStatus("等待游戏模块超时或权限不足，请手动接管。", true, false);
                            return;
                        default:
                            return;
                    }
                }
                _discovery.Handled(game);
                if (!_manualDiscovery) { _manualDiscovery = true; NotifyChanged(); }
                string prompt = null;
                CancellationToken cancelToken = CurrentCancelToken();
                Func<bool> cancelled = () => epoch != Volatile.Read(ref _discoveryEpoch);
                UpdateStatus("正在核验游戏 PID " + game.Pid, false, false);
                bool ok = await Task.Run(() => _engine.Attach(game, path, !manual, null, out prompt, out error, cancelToken, request));
                if (ClosedUi || cancelled()) return;
                if (!ok)
                {
                    if (!manual || prompt == null || !Confirm("核实签名", DiagLogger.RedactSensitivePaths(error) + "\n仅在信任这两个文件时确认接管。") ||
                        !await Task.Run(() => _engine.Attach(game, path, false, prompt, out prompt, out error, cancelToken, request)))
                    {
                        if (!ClosedUi && !cancelled()) UpdateStatus(error ?? "已取消接管。", true, false);
                        return;
                    }
                }
                if (!ClosedUi && !cancelled()) Refresh(_engine.State);
            }
            catch (Exception ex) { if (!ClosedUi) UpdateStatus(ex.Message, true, false); }
            finally
            {
                bool update = _manualDiscovery || Closing;
                _discovering = _manualDiscovery = false;
                if (update) NotifyChanged();
            }
        }

        private bool IgnoreLaunchResult(bool cancelled, bool handedOff, bool created)
        {
            if (ClosedUi || Closing) return true;
            if (!cancelled) return false;
            // _isLaunching serializes manual requests and blocks discovery until finally.
            if (handedOff) Refresh(_engine.State);
            else if (created && (_engine.State == EngineState.Idle || _engine.State == EngineState.GameExited || _engine.State == EngineState.UserStopped))
                UpdateStatus("游戏进程已创建，工具未接管。若游戏仍在运行，可选择‘接管已运行游戏’。", false, true);
            return true;
        }

        internal static string BuildArguments(AppConfig request, bool multi) =>
            multi ? request.LaunchArgs : request.LaunchArgs + DisplayManager.LaunchArguments(request);

        internal Func<bool> CommitInstances;
        internal async Task Launch()
        {
            try{await LaunchCore();}
            catch(NativeStateReadException ex){
                DiagLogger.LogException("Session","Snapshot",ex);
                if(!ClosedUi){Restore();UpdateStatus("无法确认进程状态，已停止操作。",true,false);}
            }
        }
        private async Task LaunchCore()
        {
            if (AppLifetime.Offline || Closing || Stopping) return;
            if (_scanning || _discovering)
            {
                UpdateStatus("正在核验安装路径或进程，请稍后再试。", false, true);
                return;
            }
            bool multi = _config.UnlockMultiInstance;
            int count = multi ? Math.Clamp(_config.MultiInstanceCount, 1, 10) : 1;
            EngineState currentState = _engine.State;
            if (CanSubmit != null && !CanSubmit()) return;
            if (_isLaunching || AnyLiveSession() ||
                currentState == EngineState.Launching ||
                currentState == EngineState.Initializing ||
                currentState == EngineState.Monitoring || (multi && AnyOccupied()))
            {
                Restore();
                Notify("提示", multi ? "已有实例正在运行或等待处理，请先关闭现有实例。" : "游戏已经在运行中，可以实时修改目标帧率。");
                return;
            }

            if (!multi && currentState == EngineState.MonitoringError)
            {
                if(!_engine.CanRetryMonitoring)return;
                string retryError = null;
                _isLaunching = true;
                try
                {
                    NotifyChanged();
                    bool ok = await Task.Run(() => _engine.CheckTrackedProcessExited() || _engine.RetryMonitoring(out retryError));
                    if (ClosedUi) return;
                    if (!ok) UpdateStatus(retryError, true, false);
                    Refresh(_engine.State);
                }
                catch (Exception ex) { if (!ClosedUi) UpdateStatus(ex.Message, true, false); }
                finally { _isLaunching = false; NotifyChanged(); }
                return;
            }

            if(CommitInstances!=null && !CommitInstances())return;
            if(!CommitLaunch())return;
            int attempted=-1;
            var batch = multi ? new List<OwnedSession>(count) : null;
            bool committed = false;
            string failure = null;
            bool declined = false;
            int epoch = _discoveryEpoch;
            bool Cancelled() => epoch != Volatile.Read(ref _discoveryEpoch) || Closing || ClosedUi;
            _isLaunching = true;
            try
            {
                NotifyChanged();

                string selectedPath, pathError;
                if (!FpsUnlockerEngine.ValidateGameExecutablePath(PathText(), out selectedPath, out pathError))
                {
                    UpdateStatus(pathError, true, false);
                    return;
                }
                _config.GamePath = selectedPath;
                _config.LaunchArgs = Arguments().Trim();
                Save();
                if (CanSubmit != null && !CanSubmit()) return;

                using var request = _config.Snapshot();
                if (multi)
                {
                    // Extra engine wrappers are created lazily and retained so per-instance targets and
                    // monitors stay independent. Index 0 can also override the global target.
                    EnsureEngines(count, _config);
                    for (int i = 0; i < count; i++)
                    {
                        var target = EngineAt(i);
                        target.Options = _config;
                        target.TargetFps = request.TargetFor(i, request.TargetFps);
                    }
                }

                if (!multi) _engine.TargetFps=request.TargetFps;
                CancellationToken cancelToken = CurrentCancelToken();
                string arguments;
                try { arguments = BuildArguments(request, multi); }
                catch (IOException ex) { UpdateStatus(ex.Message, true, false); return; }

                string approvedForRun = null;
                for (int i = 0; i < count; i++)
                {
                    if (Cancelled()) return;
                    attempted=i;
                    FpsUnlockerEngine targetEngine = EngineAt(i);
                    if (multi) UpdateDynamicStatus(LaunchProgress(i + 1, count), false, false);
                    string promptIdentity = null, err = null;

                    async Task<bool> Attempt(string approval)
                    {
                        var outcome = new FpsUnlockerEngine.LaunchOutcome();
                        // Launch is dispatcher-serialized. A created child owns precisely
                        // the next generation, including failed handoff before worker start.
                        long expected = multi ? targetEngine.SessionGeneration + 1 : 0;
                        try
                        {
                            bool success = await Task.Run(() => targetEngine.StartLaunchAttempt(selectedPath, arguments,
                                approval, out promptIdentity, out err, request, cancelToken, outcome));
                            if (!multi && IgnoreLaunchResult(Cancelled(), success, outcome.Created)) return false;
                            return success;
                        }
                        finally
                        {
                            if (multi && outcome.Created) batch.Add(new(targetEngine, expected,i+1));
                        }
                    }

                    bool ok = await Attempt(approvedForRun);
                    if (Cancelled()) return;
                    if (!ok && promptIdentity != null)
                    {
                        Restore();
                        string prompt = string.Format(
                            "{0}\n\n" +
                            "说明：仅当您确认 PetitPlanet.exe 与 UnityPlayer.dll 均为可信原版文件时选择“是”继续（此确认仅对本次启动有效，不会写入配置文件，且不会跳过 PE、特征码、初始值及内存边界校验）。",
                            DiagLogger.RedactSensitivePaths(err));

                        bool approved = Confirm("数字签名状态确认", prompt);
                        if (Cancelled()) return;
                        if (!approved)
                        {
                            declined = true;
                            failure = "已取消多开启动。";
                            if (!multi) UpdateStatus("已取消启动未确认数字签名状态的程序。", false, true);
                            return;
                        }
                        string approvedThis = promptIdentity;
                        ok = await Attempt(approvedThis);
                        if (Cancelled()) return;
                        if (ok) approvedForRun = approvedThis;
                    }
                    if (!ok)
                    {
                        failure = DiagLogger.RedactSensitivePaths(err ?? "启动失败。");
                        if (!multi)
                        {
                            UpdateStatus("错误：" + failure, true, false);
                            Notify("启动失败", failure);
                        }
                        return;
                    }
                    Refresh(targetEngine.State);
                    if (multi && batch.Exists(s => s.Engine.State == EngineState.MonitoringError))
                    {
                        failure = "多开启动未完成。";
                        return;
                    }
                }
                if (Cancelled()) return;
                if (multi)
                {
                    bool Ready(OwnedSession s) {
                        var snap=s.Engine.CaptureStatus();
                        return Verified(snap,s.Generation);
                    }
                    var clock=System.Diagnostics.Stopwatch.StartNew();
                    while (!batch.TrueForAll(Ready) && clock.ElapsedMilliseconds<65000) {
                        if (Cancelled() || batch.Exists(s=>!HasLiveSession(s.Engine))) return;
                        await Task.Delay(125);
                    }
                    if (Cancelled() || batch.Count!=count || !batch.TrueForAll(Ready)) return;
                }
                if (request.MinimizeOnLaunch) Hide();
                committed = true;
            }
            catch (Exception ex)
            {
                failure = DiagLogger.RedactSensitivePaths(ex.Message);
                if (!multi && !ClosedUi) UpdateStatus(failure, true, false);
            }
            finally
            {
                try
                {
                    if (multi && !committed && (batch.Count != 0 || failure != null || Cancelled()))
                    {
                        var states=Plan(count,attempted,Cancelled()||declined);
                        var incomplete=new List<OwnedSession>();
                        foreach(var s in batch){
                            try {
                                string state=Classify(s.Engine.CaptureStatus(),s.Generation);
                                states[s.Number-1]=state;
                                if(state=="未完成核验"){
                                    SuppressAutoQuit(s.Engine,s.Generation);
                                    incomplete.Add(s);
                                }
                            } catch(NativeStateReadException){states[s.Number-1]="状态待确认";}
                        }
                        var results=await CloseTogether(incomplete,s=>s.Engine.CloseSession(s.Generation));
                        for(int j=0;j<results.Length;j++)
                            if(results[j]==CloseResult.Requested) incomplete[j].Engine.DeclineForce(incomplete[j].Generation);
                        var summary=FinalStates(batch,incomplete,results,states,s=>s.Engine.CaptureStatus());
                        if(!ClosedUi && !Closing) Restore();
                        rollbackUnconfirmed = Closing && (summary.Failed != 0 || summary.Pending != 0);
                        if (!ClosedUi)
                        {
                            bool cancelled = Cancelled() || declined;
                            var detail = RollbackStatus(cancelled ? "已取消多开启动。" : failure ?? "多开启动未完成。", summary);
                            UpdateDynamicStatus(detail, !cancelled || summary.Failed != 0, cancelled || summary.Pending != 0);
                            if (!Closing)
                                Notify(cancelled ? "已取消多开启动。" : "多开启动失败", detail()+"\n"+DescribeRows(states));
                        }
                    }
                }
                finally { _isLaunching = false; NotifyChanged(); }
            }
        }
    }
}
