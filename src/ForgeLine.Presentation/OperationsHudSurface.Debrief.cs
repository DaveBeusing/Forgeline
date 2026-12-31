using ForgeLine.Game;

namespace ForgeLine.Presentation;

internal sealed partial class OperationsHudSurface
{
    // The report never changes, so its lines are only written once.
    private MatchDebriefSummary? _unitReport;
    private System.Globalization.CultureInfo? _unitCulture;
    private string[] _unitLines=[];
    private string[] UnitLines(MatchDebriefSummary? report)
    {
        var culture=System.Globalization.CultureInfo.CurrentUICulture;
        if(!ReferenceEquals(report,_unitReport) || !ReferenceEquals(culture,_unitCulture))
        {_unitReport=report;_unitCulture=culture;_unitLines=report is null?[]:[..report.BestUnits.Select(RankText.Report)];}
        return _unitLines;
    }

    // Words for lines that are put together anew in every frame.
    private readonly Dictionary<string,string> _logWords=new(StringComparer.Ordinal);
    private System.Globalization.CultureInfo? _logCulture;
    private ReadOnlySpan<char> LogWords(ReadOnlySpan<char> text)
    {
        var culture=System.Globalization.CultureInfo.CurrentUICulture;
        if(!ReferenceEquals(culture,_logCulture) || _logWords.Count>256){_logCulture=culture;_logWords.Clear();}
        if(_logWords.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(text,out string? words))return words;
        string label=text.ToString();return _logWords[label]=string.Join(" / ",label.Split(" / ").Select(LogPart));
    }
    private static void MatchTime(ref OperationsTextBuilder text,MatchDebriefSummary report,ulong tick)
    {
        Span<char> clock=stackalloc char[16];
        text.Append(clock[..ReadoutFormat.ShortClock(clock,TimeSpan.FromSeconds((tick-report.StartedAtTick)/(double)report.TickRate))]);
    }
    private static string LogPart(string part)
    {
        string words=HudText.Menu(part);if(!ReferenceEquals(words,part) && words!=part)return words;
        // Goods and units have their words in the interface. An amount can follow.
        int space=part.LastIndexOf(' ');string amount=space>0 && char.IsAsciiDigit(part[^1])?part[space..]:"";
        return HudText.Get(part[..^amount.Length]) is {Length:>0} name?name+amount:part;
    }

    private void RenderDebrief(in GameplayHudRenderContext context,in MatchDebriefView view)
    {
        if(view.Resolve(context.Snapshot) is { } shown && view.ShowsReport(shown)){RenderReport(context,view,shown);return;}
        _bounds=MatchDebriefLayout.Panel(context.Layout);_scale=MatchDebriefLayout.Scale(context.Layout);
        if(_bounds.IsEmpty || _scale<=0)return;
        var panel=_bounds;_panelOpacity=1;_panelText=true;LastPanelTextSize=MathF.Max(14,14*_scale);
        if(!_skin.Panel(panel,"panel.primary",.9f))Quad(panel,GameplayHudVisualStyle.PanelBackground with {W=.9f});
        var experience=context.Snapshot.PlayerExperience!.Value;
        var report=view.Resolve(context.Snapshot);
        var units=UnitLines(report);
        Span<char> text=stackalloc char[256];var b=new OperationsTextBuilder(text);
        b.Append(PlayerSystemHudModel.ResolveMatchResultLabel(experience.MatchStatus));b.Append(" / AFTER ACTION");
        if(report is {EnemyCommander:not OpponentCommanderId.None}){b.Append(" / ");b.Append(RankText.EnemyCommander(report.EnemyCommander));}
        DebriefLine(panel,8,b.Written,true);
        b=new(text);b.Append(view.SavedReport is null?"CURRENT FIRST/LATEST":"SAVED FIRST/LATEST");
        if(report is not null)
        {
            b.Append(" / ");b.Append(report.Outcome switch {MatchDebriefOutcome.Victory=>"VICTORY",MatchDebriefOutcome.Defeat=>"DEFEAT",MatchDebriefOutcome.Draw=>"DRAW",_=>"INCOMPLETE"});
            b.Append(" / ");MatchTime(ref b,report,report.ResultAtTick??report.ObservedThroughTick);b.Append(" / ");b.Append(report.Scenario);
        }
        else b.Append(" / EVIDENCE UNAVAILABLE");
        DebriefLine(panel,34,b.Written);
        b=new(text);b.Append(string.IsNullOrEmpty(view.Feedback)?ReasonText(report?.Reason??MatchDebriefReason.Unknown):view.Feedback);
        if(string.IsNullOrEmpty(view.Feedback) && report is {TownRating:>0}){b.Append(" / RATING ");b.Number(report.TownRating,"0");b.Append(" OF 5");}
        DebriefLine(panel,62,b.Written);
        DebriefControl(context.Layout,view,2,CategoryText(view.Filter));
        b=new(text);b.Append("PAGE ");b.Number(Math.Max(0,view.Page)+1,"0");b.Append(" / NEXT");
        DebriefControl(context.Layout,view,3,b.Written,report is not null);
        DebriefControl(context.Layout,view,4,view.Coverage?"EVENT DETAILS":"COVERAGE");
        for(int row=0;row<MatchDebriefLayout.Rows;row++)
        {
            int index=MatchDebriefLayout.EventIndex(report,view,row);b=new(text);
            if(index>=0)
            {
                var item=report!.Events[index];MatchTime(ref b,report,item.Tick);b.Append(" / ");
                b.Append(EventText(item.Kind));b.Append(" / ");b.Append(item.Subject);
                if(item.Quantity is { } quantity){b.Append(" ");b.Number(quantity,"0.##");}
            }
            else if(view.Filter==MatchDebriefCategory.Forces && row<units.Length)b.Append(units[row]);
            // The result itself takes the first row. The course of the front follows, newest last.
            else if(view.Filter==MatchDebriefCategory.Result && report?.Front is { } front && FrontRow(report,view,row) is >=0 and var moment && moment<front.Count)
            {
                var item=front[moment];b.Number((item.Tick-report.StartedAtTick)/(double)report.TickRate/60,"0");b.Append(" MIN / SECTORS ");
                b.Number(item.OwnSectors,"0");b.Append(" : ");b.Number(item.EnemySectors,"0");b.Append(" / POINTS ");
                b.Number(item.OwnPoints,"0");b.Append(" : ");b.Number(item.EnemyPoints,"0");
            }
            else if(row==0)b.Append(report is null?"TIMELINE UNAVAILABLE":"NO RECORDED EVENTS FOR THIS FILTER");
            DebriefControl(context.Layout,view,10+row,b.Written,index>=0,index==view.Selected && index>=0);
        }
        if(view.Coverage || report is null || view.Selected<0 || view.Selected>=report.Events.Count)
        {
            DebriefLine(panel,300,report is {Truncated:true}?"LIMITED RETAINED RECORDS / FIRST AND LATEST ONLY":"FIRST AND LATEST RECORDED OBSERVATIONS ONLY",true);
            DebriefLine(panel,324,view.Filter switch
            {
                MatchDebriefCategory.Forces=>"UP TO THREE BEST UNITS OF EACH SIDE / BATTLE HISTORY UNAVAILABLE",
                MatchDebriefCategory.Reconnaissance=>"SCOUT COMPLETIONS ONLY / CONTACT TIMES UNAVAILABLE",
                MatchDebriefCategory.Infrastructure=>"CONVEYOR HANDOFFS ONLY / TERRITORY HISTORY UNAVAILABLE",
                _=>"EVENT QUANTITIES ARE OBSERVATIONS, NOT MATCH TOTALS"
            });
            DebriefLine(panel,348,"STRATEGIC CAUSES UNKNOWN / NO CAUSAL LINKS RECORDED");
            DebriefLine(panel,372,units.Length>0 && view.Filter!=MatchDebriefCategory.Forces?units[0]:"NO RECORDED SAFE MAP COORDINATES / R RESTART / ESC RETURN");
        }
        else
        {
            var item=report.Events[view.Selected];b=new(text);b.Append(item.Subject);
            if(item.SubjectId>0){b.Append(" / OWN SUBJECT ");b.Number(item.SubjectId,"0");}
            b.Append(" / ");b.Append(item.Evidence switch {MatchDebriefEvidence.First=>"FIRST",MatchDebriefEvidence.Latest=>"LATEST",MatchDebriefEvidence.PublicResult=>"PUBLIC RESULT",_=>"FIRST AND LATEST"});
            DebriefLine(panel,300,b.Written,true);
            DebriefLine(panel,324,item.Kind==MatchDebriefEventKind.MatchEnded?ReasonText(report.Reason):EventExplanation(item.Kind));
            DebriefLine(panel,348,item.Kind is MatchDebriefEventKind.WorkBlocked or MatchDebriefEventKind.WorkResumed?
                "THE TRIGGER IS UNKNOWN / NO POWER OR SUPPLY CAUSE INFERRED":"EVENT ORDER DOES NOT ESTABLISH STRATEGIC CAUSATION");
            DebriefLine(panel,372,"REPORT-LOCAL SUBJECTS / NO ENTITY IDS OR MAP TARGETS");
        }
        bool current=(view with {SavedReport=null}).Resolve(context.Snapshot) is not null;
        DebriefControl(context.Layout,view,5,"SAVE CURRENT",current);
        DebriefControl(context.Layout,view,6,"LOAD SAVED");
        DebriefControl(context.Layout,view,7,"CURRENT");
        DebriefControl(context.Layout,view,0,"RETURN TO MENU / ESC");
        DebriefControl(context.Layout,view,1,"RESTART / R");
        if(report?.History is not null)DebriefControl(context.Layout,view,8,"BACK TO THE REPORT");
        _bounds=panel;
    }
    private void DebriefControl(in GameplayHudLayout layout,in MatchDebriefView view,int index,ReadOnlySpan<char> label,bool enabled=true,bool selected=false,bool report=false)
    {
        var previous=_bounds;_bounds=MatchDebriefLayout.Control(layout,index,report);_line=0;
        if(!_skin.Panel(_bounds,"control.button_compact",.85f))Quad(_bounds,(selected?GameplayHudVisualStyle.PanelSelected:GameplayHudVisualStyle.PanelRaised) with {W=.85f});
        if(selected && _skin.Ready)Quad(new(_bounds.X+_scale,_bounds.Y+_scale,_bounds.Width-2*_scale,_bounds.Height-2*_scale),GameplayHudVisualStyle.Focus);
        else if(selected)Quad(Rail(_bounds),GameplayHudVisualStyle.Focus);
        else if(view.Focus==index)FocusFrame(_bounds);
        _inverse=selected && _skin.Ready;Line(LogWords(label),enabled,fit:true);_inverse=false;_bounds=previous;
    }
    private void DebriefLine(HudRect panel,float y,ReadOnlySpan<char> text,bool primary=false)
    {var old=_bounds;_bounds=new(panel.X+4*_scale,panel.Y+y*_scale,panel.Width-8*_scale,26*_scale);_line=0;Line(LogWords(text),primary);_bounds=old;}
    // With a result only five rows are left, so the oldest moment is dropped.
    private static int FrontRow(MatchDebriefSummary report,in MatchDebriefView view,int row)
    {
        int events=report.Events.Count(item=>item.Category==MatchDebriefCategory.Result);
        return view.Page>0?-1:row-events+Math.Max(0,report.Front!.Count-(MatchDebriefLayout.Rows-events));
    }
    private static string CategoryText(MatchDebriefCategory category)=>category switch
    {MatchDebriefCategory.Industry=>"INDUSTRY",MatchDebriefCategory.Supply=>"SUPPLY",MatchDebriefCategory.Reconnaissance=>"RECON",MatchDebriefCategory.Infrastructure=>"INFRASTRUCTURE",MatchDebriefCategory.Forces=>"FORCE PRESERVATION",MatchDebriefCategory.Result=>"RESULT",_=>"ALL EVENTS"};
    private static string EventText(MatchDebriefEventKind kind)=>kind switch
    {
        MatchDebriefEventKind.Extraction=>"EXTRACTION",MatchDebriefEventKind.CargoLoaded=>"CARGO PICKUP",MatchDebriefEventKind.CargoDelivered=>"CARGO DELIVERED",
        MatchDebriefEventKind.ConveyorDelivered=>"CONVEYOR HANDOFF",MatchDebriefEventKind.ProductionCompleted=>"OUTPUT COMMITTED",
        MatchDebriefEventKind.ScoutProduced=>"SCOUT PRODUCED",MatchDebriefEventKind.SupplyTruckProduced=>"SUPPLY TRUCK PRODUCED",
        MatchDebriefEventKind.FieldFuelTransferred=>"FIELD FUEL TRANSFER",MatchDebriefEventKind.FieldAmmunitionTransferred=>"FIELD AMMO TRANSFER",
        MatchDebriefEventKind.SupplyLoadCompleted=>"SUPPLY LOAD COMPLETED",MatchDebriefEventKind.ResearchCompleted=>"RESEARCH COMPLETED",
        MatchDebriefEventKind.WorkBlocked=>"WORK BLOCK OBSERVED",MatchDebriefEventKind.WorkResumed=>"WORK RESUMED",_=>"MATCH RESULT"
    };
    private static string EventExplanation(MatchDebriefEventKind kind)=>kind switch
    {
        MatchDebriefEventKind.Extraction=>"COMPLETED EXTRACTION / NOT A DEPOSIT OR STOCK TOTAL",
        MatchDebriefEventKind.CargoLoaded=>"PHYSICAL PICKUP / DELIVERY IS A SEPARATE EVENT",
        MatchDebriefEventKind.CargoDelivered or MatchDebriefEventKind.ConveyorDelivered=>"POSITIVE COMMITTED DELIVERY TO AN OWNED RECEIVER",
        MatchDebriefEventKind.ProductionCompleted=>"COMMITTED OUTPUT / STARTING STOCK IS NOT PRODUCTION",
        MatchDebriefEventKind.ResearchCompleted=>"RECORDED COMPLETION / CAPABILITY EFFECTS NOT INFERRED",
        MatchDebriefEventKind.WorkBlocked=>"AN OWNED PRODUCTION FACILITY WAS OBSERVED BLOCKED",
        MatchDebriefEventKind.WorkResumed=>"OWNED PRODUCTION RESUMED AFTER ITS OBSERVED BLOCK",
        MatchDebriefEventKind.FieldFuelTransferred or MatchDebriefEventKind.FieldAmmunitionTransferred=>"POSITIVE PHYSICAL TRANSFER TO AN OWNED UNIT",
        MatchDebriefEventKind.SupplyLoadCompleted=>"A COMPLETED SUPPLY LOADING VISIT WAS RECORDED",
        _=>"RECORDED UNIT COMPLETION / STARTING UNITS ARE EXCLUDED"
    };
    private static string ReasonText(MatchDebriefReason reason)=>reason switch
    {
        MatchDebriefReason.CommandCoreDestroyed=>"RECORDED TERMINATION: COMMAND CORE DESTROYED",
        MatchDebriefReason.Surrender=>"RECORDED TERMINATION: SURRENDER",
        MatchDebriefReason.PointGoalReached=>"RECORDED TERMINATION: POINT GOAL REACHED",
        MatchDebriefReason.TownLost=>"RECORDED TERMINATION: TOWN LOST",
        MatchDebriefReason.TownHeld=>"RECORDED TERMINATION: TOWN HELD AGAINST ALL ATTACKS",
        MatchDebriefReason.MutualCommandCoreDestruction=>"RECORDED TERMINATION: BOTH COMMAND CORES DESTROYED",
        MatchDebriefReason.AllParticipantsEliminated=>"RECORDED TERMINATION: ALL PARTICIPANTS ELIMINATED",
        _=>"TERMINATION CAUSE UNAVAILABLE"
    };
}
