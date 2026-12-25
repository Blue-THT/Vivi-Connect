using F = System.Windows.Forms;
using D = System.Drawing;
namespace ViviConnect;

sealed partial class MainForm {
    readonly AdaptiveHistory smartHistory=new();
    readonly FailureGate failureGate=new();
    readonly DarkVpnSelector smartMode=new(){Placeholder="Режим подбора BAT",AccessibleName="Умный подбор BAT",Font=new D.Font("Segoe UI",10)};
    bool monitoring;
    CancellationTokenSource? monitoringCancel;
    DateTime nextMonitor=DateTime.UtcNow.AddSeconds(35);
    void SetupSmartMode(){
        smartMode.Items.AddRange(new object[]{"Ручной выбор BAT","Умный запуск · память сети","Умный запуск + автопереключение"});
        smartMode.SelectedIndex=Math.Clamp(p.SmartMode,0,2);
        smartMode.SelectedIndexChanged+=(_,_)=>{
            if(smartMode.SelectedIndex<0)return;
            p.SmartMode=smartMode.SelectedIndex;monitoringCancel?.Cancel();failureGate.Reset();Save();
            WriteLog("Подбор BAT: "+smartMode.SelectedItem+". Активное соединение не изменено.");
        };
    }
    bool DirectProbeAllowed(bool manualConfirmedOff=false){
        // A tunnel can make an otherwise broken BAT appear healthy. Never
        // learn or auto-failover when a VPN is active or its state is unknown.
        if(VpnClients.ActiveTunnels().Length!=0)return false;
        if(!VpnClients.ValidPath(p.VpnPath))return true;
        if(manualConfirmedOff&&!integration.CanAutomate)return true;
        var state=integration.VpnStatus();
        // Amnezia uses a detectable tunnel adapter; off-desktop UI can
        // temporarily be unknown even though that adapter is confirmed down.
        return state==VpnState.Off||((manualConfirmedOff||VpnClients.IsAmnezia(p.VpnPath))&&state!=VpnState.On);
    }
    void RememberScores(string? key,IEnumerable<Score> scores){
        if(key==null)return;
        try{smartHistory.Record(key,scores);}catch(Exception e){WriteLog("Не удалось сохранить рейтинг сети: "+e.Message);}
    }
    void CommitStrategy(string file){
        void Apply(){p.Strategy=file;strategies.SelectedItem=file;pendingTuningRestart=false;Save();UpdateStrategy();}
        if(InvokeRequired)Invoke(new Action(Apply));else Apply();
    }
    void LogProbeScore(Score score,string prefix){
        WriteLog(prefix+" "+score.File+" · критические "+score.CriticalPassed+"/4"+
            (score.Checks.Length>4?" · дополнительные "+score.AuxiliaryPassed+"/4":"")+". "+
            string.Join("  •  ",Core.Probes.Zip(score.Checks,(pr,ch)=>pr.Name+": "+(ch.Success?"OK":"FAIL")+" ("+ch.Detail+")")));
    }
    void LogDiagnostics(Check[] diagnostics){
        WriteLog("Диагностика вне рейтинга: "+string.Join("  •  ",NetworkProbes.Diagnostic.Zip(diagnostics,(pr,ch)=>pr.Name+": "+(ch.Success?"OK":"FAIL")+" ("+ch.Detail+")")));
    }
    async Task StartSmart(CancellationToken ct,bool manualConfirmedOff=false){
        RequireStrategy();string original=p.Strategy,folder=p.Folder;
        if(p.SmartMode==0){await integration.StartZapret(original,ct,manualConfirmedOff);return;}
        string? key=AdaptiveHistory.Key(folder);
        var saved=smartHistory.Candidates(key,Core.Strategies(folder));
        string preferred=saved.FirstOrDefault()??original;
        if(key==null||!DirectProbeAllowed(manualConfirmedOff)){
            // Preserve combined operation. A previous direct-network result
            // can be used, but no current success is attributed to Zapret.
            WriteLog(key==null?"Сеть не определена. Запуск выбранного BAT без автообучения.":"Сеть через VPN или состояние неизвестно. Запуск без проверки и автообучения.");
            await integration.StartZapret(preferred,ct,manualConfirmedOff);
            if(preferred!=original)CommitStrategy(preferred);
            return;
        }
        var candidates=saved.Take(2).Append(original).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        string? running=null;bool allowed=true;
        bool Safe()=>allowed&&DirectProbeAllowed(manualConfirmedOff)&&AdaptiveHistory.Key(folder)==key&&
            (integration.ProcessStatus()=="не запущен"||running!=null&&integration.ManagedZapretAlive(folder,running));
        try{
            WriteLog(saved.Length>0?"Умный запуск: пробуем сохранённый рейтинг этой сети.":"Умный запуск: истории пока нет, проверяем выбранный BAT. Полный подбор расширит рейтинг.");
            var chosen=await AdaptiveSelection.FirstWorking(candidates,Safe,async(file,token)=>{
                try{
                    await integration.StartZapret(file,token,true,isolate:true,strictManaged:true);running=file;
                    token.ThrowIfCancellationRequested();
                    if(!DirectProbeAllowed(manualConfirmedOff)||AdaptiveHistory.Key(folder)!=key){allowed=false;return false;}
                    var score=await NetworkProbes.Test(file,true,token);
                    LogProbeScore(score,"Быстрая проверка:");
                    if(!DirectProbeAllowed(manualConfirmedOff)||AdaptiveHistory.Key(folder)!=key){allowed=false;return false;}
                    RememberScores(key,[score]);
                    if(score.CriticalAll)return true;
                    if(candidates.Length>1){
                        var diag=await NetworkProbes.Diagnose(token,true);LogDiagnostics(diag);
                        if(!NetworkProbes.Online(diag)){allowed=false;WriteLog("Нет контрольного доступа к сети. Автоперебор остановлен.");}
                    }
                    return false;
                }catch(OperationCanceledException){throw;}catch(Exception e){
                    WriteLog("Быстрый запуск "+file+": "+e.Message);
                    if(integration.ManagedZapretAlive(folder,file))running=file;
                    return false;
                }
            },ct);
            if(chosen!=null){CommitStrategy(chosen);WriteLog("Подтверждён лучший известный BAT: "+chosen+" (4/4 критических).");return;}
            // Do not repeatedly restart filters after an ambiguous or masked
            // test. Restore the user's selected BAT if route and ownership
            // are still confirmed; otherwise leave the live connection alone.
            if(DirectProbeAllowed(manualConfirmedOff)&&AdaptiveHistory.Key(folder)==key&&
                (integration.ProcessStatus()=="не запущен"||running!=null&&integration.ManagedZapretAlive(folder,running))){
                if(running!=original||!integration.ManagedZapretAlive(folder,original)){
                    await integration.StartZapret(original,ct,true,isolate:true,strictManaged:true);running=original;
                }
                WriteLog("Нет подтверждения 4/4. Оставлен выбранный BAT; запусти полный подбор при необходимости.");
            }else if(running!=null&&integration.ManagedZapretAlive(folder,running)){
                CommitStrategy(running);WriteLog("Условия сети изменились. Оставлен текущий BAT без дальнейших переключений.");
            }else if(integration.ProcessStatus()=="не запущен"){
                // The user requested an ordinary start; if no automatic
                // candidate was started, fall back to their manual choice.
                await integration.StartZapret(original,ct,manualConfirmedOff,strictManaged:true);running=original;
                WriteLog("Запуск выбранного BAT без подтверждённого рейтинга.");
            }else throw new InvalidOperationException("Не удалось безопасно подтвердить запуск: обнаружен другой процесс Zapret.");
        }catch(OperationCanceledException){
            if(running!=null&&integration.ManagedZapretAlive(folder,running)){
                using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try{await integration.StopManagedZapret(stop.Token);}catch(Exception e){WriteLog("После отмены не удалось остановить наш BAT: "+e.Message);}
            }
            throw;
        }
    }
    async Task MonitorSmart(){
        if(testMode||p.SmartMode!=2||op!=null||training||monitoring||DateTime.UtcNow<nextMonitor)return;
        nextMonitor=DateTime.UtcNow.AddSeconds(35);monitoring=true;
        var cancel=new CancellationTokenSource();monitoringCancel=cancel;
        string folder=p.Folder,file=p.Strategy;
        try{
            if(!integration.ManagedZapretAlive(folder,file)||!DirectProbeAllowed()){failureGate.Reset();return;}
            var key=AdaptiveHistory.Key(folder);if(key==null){failureGate.Reset();return;}
            bool Same()=>!IsDisposed&&p.SmartMode==2&&op==null&&!training&&p.Folder==folder&&p.Strategy==file&&
                integration.ManagedZapretAlive(folder,file)&&DirectProbeAllowed()&&AdaptiveHistory.Key(folder)==key;
            var score=await NetworkProbes.Test(file,true,cancel.Token,TimeSpan.FromSeconds(5));
            if(!Same())return;
            if(score.CriticalAll){failureGate.Observe(key+"|"+file,true,true,DateTime.UtcNow);RememberScores(key,[score]);return;}
            var diag=await NetworkProbes.Diagnose(cancel.Token,true);if(!Same())return;
            LogProbeScore(score,"Контроль:");LogDiagnostics(diag);
            bool online=NetworkProbes.Online(diag);
            if(online)RememberScores(key,[score]);else WriteLog("Контрольная сеть недоступна. BAT не переключаем.");
            if(!failureGate.Observe(key+"|"+file,false,online,DateTime.UtcNow))return;
            var alternatives=smartHistory.Candidates(key,Core.Strategies(folder)).Where(x=>!x.Equals(file,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if(alternatives.Length==0){WriteLog("Нет ранее подтверждённых резервных BAT. Полный подбор доступен вручную.");return;}
            if(!Same())return;
            WriteLog("Два последовательных сбоя; проверяем резервный BAT.");
            await Run(ct=>AutoSwitch(folder,file,key,alternatives,ct),quiet:true);
        }catch(OperationCanceledException){}catch(Exception e){WriteLog("Автоконтроль: "+e.Message);}
        finally{
            if(monitoringCancel==cancel)monitoringCancel=null;
            cancel.Dispose();monitoring=false;
            nextMonitor=DateTime.UtcNow.AddSeconds(35);
        }
    }
    async Task AutoSwitch(string folder,string original,string key,string[] alternatives,CancellationToken ct){
        string? running=original;bool success=false;
        bool Safe()=>p.SmartMode==2&&p.Folder==folder&&DirectProbeAllowed()&&AdaptiveHistory.Key(folder)==key&&
            (integration.ProcessStatus()=="не запущен"||running!=null&&integration.ManagedZapretAlive(folder,running));
        if(!integration.ManagedZapretAlive(folder,original)||!Safe())return;
        try{
            string? winner=await AdaptiveSelection.FirstWorking(alternatives,Safe,async(file,token)=>{
                try{
                    await integration.StartZapret(file,token,true,isolate:true,strictManaged:true);running=file;
                    if(!Safe())return false;
                    var score=await NetworkProbes.Test(file,true,token,TimeSpan.FromSeconds(5));
                    LogProbeScore(score,"Резерв:");
                    if(!Safe())return false;RememberScores(key,[score]);return score.CriticalAll;
                }catch(OperationCanceledException){throw;}catch(Exception e){
                    WriteLog("Резервный BAT: "+e.Message);
                    if(integration.ManagedZapretAlive(folder,file))running=file;return false;
                }
            },ct);
            if(winner!=null&&integration.ManagedZapretAlive(folder,winner)){CommitStrategy(winner);success=true;WriteLog("Автопереключение: "+winner+" (4/4).");}
        }finally{
            if(!success){
                if(Safe()){
                    using var restore=new CancellationTokenSource(TimeSpan.FromSeconds(18));
                    try{
                        if(!integration.ManagedZapretAlive(folder,original))await integration.StartZapret(original,restore.Token,true,isolate:true,strictManaged:true);
                        CommitStrategy(original);WriteLog("Резервный BAT не подтверждён. Возвращён прежний BAT.");
                    }catch(Exception e){WriteLog("Не удалось вернуть прежний BAT: "+e.Message);}
                }else if(running!=null&&integration.ManagedZapretAlive(folder,running)){CommitStrategy(running);WriteLog("Сеть изменилась; дальнейшие переключения остановлены.");}
                else WriteLog("Автопереключение остановлено: условия или процессы изменились.");
            }
        }
    }
}
