using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public readonly record struct ConveyorPreviewRequest(ulong Id, PlayerId Issuer, ConveyorBuildRequest Request);
public sealed record ConveyorConstructionReadModel(ulong RequestId, SimulationTick Tick,
    ConveyorPlan? Preview, double AvailableSteel, IReadOnlyList<ConveyorOwnedPiece> Pieces,
    IReadOnlyList<ConveyorBuildingPort> Ports)
{
    public string BeltMaterials { get; init; } = string.Empty;
    public IReadOnlyList<ConveyorPortInformation> PortInformation { get; init; } = Array.Empty<ConveyorPortInformation>();
    public BuildingConveyorConnectionSnapshot? SelectedBuildingConnections { get; init; }
}
public readonly record struct ConveyorFeaturePresentationMetadata(ConveyorPlacement Placement, string State)
{
    public bool IsSpecified => State is not null;
    public string Mesh(int lod=0) => "infrastructure.directorate.conveyor."+
        ConveyorGeometry.Slug(Placement.Module)+"."+State+(lod==0?"":".lod"+lod);
    public static string Surface(ConveyorLinkStatus status)=>status switch
    {
        ConveyorLinkStatus.Flowing=>"flowing",ConveyorLinkStatus.Offline=>"unpowered",
        ConveyorLinkStatus.Structural=>"structural_intact",ConveyorLinkStatus.Disconnected=>"disconnected",
        ConveyorLinkStatus.Blocked=>"blocked",ConveyorLinkStatus.Congested=>"congested",
        ConveyorLinkStatus.Damaged=>"damaged",ConveyorLinkStatus.Critical=>"critical",
        ConveyorLinkStatus.Destroyed=>"destroyed",_=>"idle_no_input"
    };
}

public sealed class RtsConveyorConstructionController
{
    private readonly ConveyorEndpointPicker _endpoints = new();
    private Vector3? _anchor;
    private Vector2? _anchorPointer;
    private ConveyorBuildRequest? _pending;
    private ConveyorBuildRequest? _requested;
    private ulong _requestId;
    private PlayerCommandCorrelationId _correlation;
    private SimulationSessionId _session;
    private bool _leftDown;
    private bool _awaiting;
    private int _width,_height;
    private float _scale;
    private EntityId _sourcePort;
    private ConveyorEndpoint? _firstEndpoint;
    private SimulationTick _firstEndpointTick;
    private ConveyorEndpoint? _snappedEndpoint;
    private Vector3? _smoothedSnapPosition;
    private Vector3? _lastFreeGrid;
    private ConveyorSnapFailure _snapWarning;
    private SimulationTick _endpointTick;
    private Vector3? _pointerTarget;
    private double _availableSteel;
    public bool IsActive { get; private set; }
    public Vector3? GridCenter => IsActive && Edit == ConveyorEdit.Build ? _pointerTarget : null;
    public ConveyorModule Module { get; private set; }
    public ConveyorEdit Edit { get; private set; }
    public BuildingOrientation Orientation { get; private set; }
    public int Tier { get; private set; }
    public bool XFirst { get; private set; }=true;
    public ConveyorPlan? Preview { get; private set; }
    public bool Current { get; private set; }
    public string Feedback { get; private set; }=string.Empty;
    public string Hint => $"CONVEYOR {Edit} / {ConveyorGeometry.Name(Module)} / TIER {Tier} / "+
        (_awaiting?"REQUEST PENDING":Edit!=ConveyorEdit.Build?"CLICK OWN CONVEYOR":Module!=ConveyorModule.Route?
            "CLICK TO PLACE PART":_anchor.HasValue
                ? _firstEndpoint is { Input: true } ? "SELECT COMPATIBLE OUTPUT" : "SELECT COMPATIBLE INPUT"
                : "SELECT INPUT OR OUTPUT / SHIFT SELECTS INPUT AT DUAL-ROLE SOCKETS") +
        " / GRID 4 M / Q E ROTATE / TAB BEND / T TIER / V EDIT / ESC CANCEL";
    public void Begin(ConveyorModule module)
    {
        Module=module; if(module==ConveyorModule.Overpass)Tier=0; IsActive=true; Edit=ConveyorEdit.Build; _anchor=null;_anchorPointer=null;_sourcePort=default;_firstEndpoint=null;_firstEndpointTick=default;
        _snappedEndpoint=null;_smoothedSnapPosition=null;_lastFreeGrid=null;_snapWarning=ConveyorSnapFailure.None;_pointerTarget=null;
        _requested=null;Preview=null;Current=false; Feedback=string.Empty;
    }
    public void Cancel(PresentationInteractionState interaction)
    {
        IsActive=false;_anchor=null;_anchorPointer=null;_pending=null;_requested=null;Preview=null;_sourcePort=default;_firstEndpoint=null;_firstEndpointTick=default;
        _snappedEndpoint=null;_smoothedSnapPosition=null;_lastFreeGrid=null;_snapWarning=ConveyorSnapFailure.None;_pointerTarget=null;
        Current=false;interaction.SetConveyorRequest(null);
        // An already submitted command remains authoritative; UI cancellation
        // cannot retract it. Its correlation is still consumed on completion.
    }
    public void Update(InputState input,RtsCamera camera,ITerrainQuery terrain,
        PresentationSnapshot? snapshot,PresentationInteractionState interaction,
        PlayerId issuer,int width,int height,bool captured,float scale)
    {
        bool reset=_session.IsSpecified && snapshot?.SessionId!=_session ||
            _width!=0 && (_width!=width || _height!=height || _scale!=scale);
        _width=width;_height=height;_scale=scale;
        if(snapshot is not null)_session=snapshot.SessionId;
        if(reset){_awaiting=false;_correlation=default;}
        if(reset || input.FocusLostThisFrame || snapshot?.PlayerExperience?.IsMatchComplete==true)
        {Cancel(interaction);_leftDown=input.IsMouseButtonDown(PlatformMouseButton.Left);return;}
        if(input.WasKeyPressed(PlatformKey.Escape) || input.TryGetMousePressPosition(PlatformMouseButton.Right,out _))
        {Cancel(interaction);return;}
        bool left=input.IsMouseButtonDown(PlatformMouseButton.Left);
        bool click=(left || input.TryGetMousePressPosition(PlatformMouseButton.Left,out _)) && !_leftDown;
        _leftDown=left;
        if(captured){Preview=null;Current=false;_requested=null;_snappedEndpoint=null;_smoothedSnapPosition=null;_lastFreeGrid=null;_snapWarning=ConveyorSnapFailure.None;_pointerTarget=null;_anchor=null;_anchorPointer=null;_firstEndpoint=null;_firstEndpointTick=default;interaction.SetConveyorRequest(null);return;}
        if(_awaiting)return;
        if (_anchor.HasValue && _firstEndpoint is { } first &&
            (snapshot is null || snapshot.Tick.Value < _firstEndpointTick.Value ||
             !AnchorIsCurrent(snapshot, issuer, first)))
        {
            _anchor = null; _anchorPointer = null; _firstEndpoint = null; _firstEndpointTick = default;
            _requested = null; Preview = null; Current = false;
            interaction.SetConveyorRequest(null);
            Feedback = "START SOCKET UNAVAILABLE / SELECT AN OWN FREE ENDPOINT";
            return;
        }
        if(input.WasKeyPressed(PlatformKey.Q))Orientation=(BuildingOrientation)(((int)Orientation+3)%4);
        if(input.WasKeyPressed(PlatformKey.E))Orientation=(BuildingOrientation)(((int)Orientation+1)%4);
        if(input.WasKeyPressed(PlatformKey.Tab))XFirst=!XFirst;
        if(input.WasKeyPressed(PlatformKey.T))Tier=1-Tier;
        if(input.WasKeyPressed(PlatformKey.V)){Edit=(ConveyorEdit)(((int)Edit+1)%4);_anchor=null;_anchorPointer=null;_firstEndpoint=null;_firstEndpointTick=default;}
        if(!input.HasPointerPosition || !camera.TryScreenPointToWorldOnHorizontalPlane(input.PointerPosition,
            camera.GroundHeight,width,height,out Vector3 pointer) || !terrain.TrySampleHeight(pointer.X,pointer.Z,out float ground))
        {Preview=null;Current=false;_requested=null;_snappedEndpoint=null;_smoothedSnapPosition=null;_lastFreeGrid=null;_snapWarning=ConveyorSnapFailure.None;_pointerTarget=null;interaction.SetConveyorRequest(null);return;}
        Vector3 target=ConveyorSnapSelector.SnapGrid(pointer with {Y=ground},_lastFreeGrid);
        // Grid sampling is advisory: an exact owned socket may still be valid
        // if the nearest free grid cell crosses the terrain boundary.
        if (terrain.TrySampleHeight(target.X,target.Z,out float snappedGround))
            target.Y=snappedGround;
        float departurePixels=4*(float.IsFinite(scale)?Math.Clamp(scale,.5f,4):1);
        if(_anchorPointer is {} anchorPointer && Vector2.DistanceSquared(input.PointerPosition,anchorPointer)>departurePixels*departurePixels)
            _anchorPointer=null;
        if(_anchorPointer.HasValue && _anchor is {} anchor)target=anchor;
        EntityId destination=default;
        _endpoints.ResetFailure();
        _snapWarning=ConveyorSnapFailure.None;
        ConveyorEndpoint? previousSnap = _snappedEndpoint;
        _snappedEndpoint=null;
        bool snapModule=false;
        if(!_anchor.HasValue)_sourcePort=default;
        if(Edit==ConveyorEdit.Build && Module==ConveyorModule.Route && !_anchorPointer.HasValue)
        {
            bool picked = _anchor.HasValue
                ? _endpoints.TryPick(snapshot, issuer, camera, input.PointerPosition, width, height,
                    scale, _firstEndpoint is { } start ? !start.Input : true,
                    out ConveyorEndpoint routeEndpoint, previous: previousSnap)
                : _endpoints.TryPickEither(snapshot, issuer, camera, input.PointerPosition, width, height,
                    scale, out routeEndpoint, previous: previousSnap,
                    preferInputOnTie: input.IsKeyDown(PlatformKey.LeftShift) ||
                        input.IsKeyDown(PlatformKey.RightShift));
            if (picked)
            {
                _snappedEndpoint = routeEndpoint; _endpointTick = snapshot!.Tick;
                target = routeEndpoint.Position;
                if (!_anchor.HasValue) Tier = routeEndpoint.Tier;
            }
        }
        else if(Edit==ConveyorEdit.Build && Module is not (ConveyorModule.Route or ConveyorModule.Support or ConveyorModule.RaisedSupport) &&
            _endpoints.TryPick(snapshot,issuer,camera,input.PointerPosition,width,height,scale,
                Module==ConveyorModule.OutputAdapter,out var mate,
                includeBuildings:Module is ConveyorModule.InputAdapter or ConveyorModule.OutputAdapter,
                previous:previousSnap))
        {
            if (ConveyorSnapSelector.TryAlign(Module,mate,out ConveyorPlacement aligned))
            {
                target=aligned.Pivot;
                Orientation=aligned.Orientation;
                Tier=aligned.Tier;
                _snappedEndpoint=mate;_endpointTick=snapshot!.Tick;snapModule=true;
                if(mate.Input)destination=mate.Building;else _sourcePort=mate.Building;
            }
            else _snapWarning=ConveyorSnapFailure.Incompatible;
        }
        if (_snapWarning == ConveyorSnapFailure.None)
            _snapWarning = _endpoints.LastFailure;
        if (Edit == ConveyorEdit.Build && Module == ConveyorModule.Route &&
            _firstEndpoint is { } initial && _snappedEndpoint is { } selectedMate &&
            initial.AllowedResourceMask >= 0 && selectedMate.AllowedResourceMask >= 0 &&
            (initial.AllowedResourceMask & selectedMate.AllowedResourceMask) == 0)
            _snapWarning = ConveyorSnapFailure.Incompatible;
        // Only the marker eases; real preview parts, route requests, exact
        // attachments and simulation snapshots always use the canonical target.
        if (_snappedEndpoint is { } selected)
        {
            Vector3 exact = selected.Position + Vector3.UnitY * 5.8f;
            _smoothedSnapPosition = _smoothedSnapPosition is { } old &&
                Vector3.DistanceSquared(old, exact) <= 144
                ? Vector3.Lerp(old, exact, .4f) : exact;
        }
        else _smoothedSnapPosition=null;
        _lastFreeGrid=_snappedEndpoint is null?target:null;
        _pointerTarget=_snappedEndpoint?.Position??target;
        EntityId entity=EntityId.Invalid;
        if(Edit!=ConveyorEdit.Build && snapshot?.Conveyors is {} read &&
            snapshot.SessionId.IsSpecified && read.Tick==snapshot.Tick)
        {
            float nearest=float.PositiveInfinity;
            foreach(var row in read.Pieces)
            {
                if(row.Piece.Owner!=issuer || !OperationsWorldOverlay.CanFocus(snapshot,row.Entity))continue;
                var b=row.Piece.Placement.Bounds;
                if(target.X<b.Minimum.X-1 || target.X>b.Maximum.X+1 || target.Z<b.Minimum.Z-1 || target.Z>b.Maximum.Z+1)continue;
                float distance=Vector2.DistanceSquared(new(pointer.X,pointer.Z),new(b.Center.X,b.Center.Z));
                if(distance>=nearest)continue;
                nearest=distance; entity=row.Entity;
                target=row.Piece.Placement.Pivot;
            }
        }
        Vector3 routeStart = _anchor ?? target, routeEnd = target;
        EntityId source = _sourcePort;
        int routeTier = Tier;
        if (Edit == ConveyorEdit.Build && Module == ConveyorModule.Route && _anchor.HasValue)
        {
            // A sink-first gesture reverses the visual planning traversal, never
            // the physical carrier direction or the authoritative port roles.
            if (_firstEndpoint is { Input: true } firstInput)
            {
                routeStart = target;
                routeEnd = _anchor.Value;
                destination = firstInput.Building;
                source = _snappedEndpoint is { Input: false } lastOutput ? lastOutput.Building : default;
                if (_snappedEndpoint is { Input: false } output) routeTier = output.Tier;
            }
            else
            {
                source = _firstEndpoint is { Input: false } firstOutput ? firstOutput.Building : default;
                destination = _snappedEndpoint is { Input: true } lastInput ? lastInput.Building : default;
            }
        }
        var request=new ConveyorBuildRequest(Edit,Module,routeStart,routeEnd,Orientation,routeTier,XFirst,entity,
            source,destination,AutomaticRouting:Module==ConveyorModule.Route,SnapToSocket:snapModule,
            AutomaticHeight:Edit==ConveyorEdit.Build);
        if(_requested!=request)
        {
            _requested=request;_requestId++;
            interaction.SetConveyorRequest(new(_requestId,issuer,request));
        }
        var result=snapshot?.Conveyors;
        _availableSteel=result?.AvailableSteel??0;
        Current=result is not null && snapshot!.SessionId.IsSpecified && result.RequestId==_requestId && result.Tick==snapshot.Tick &&
            snapshot.PlayerExperience is {IsMatchComplete:false} experience && experience.Tick==snapshot.Tick && experience.Player==issuer;
        Preview=Current?result!.Preview:null;
        if(!click)return;
        if (_snapWarning != ConveyorSnapFailure.None)
        {Feedback=SnapWarning();return;}
        if(Edit==ConveyorEdit.Build && Module==ConveyorModule.Route && !_anchor.HasValue)
        { _anchor=target;_firstEndpoint=_snappedEndpoint;_firstEndpointTick=snapshot?.Tick??default;_anchorPointer=input.PointerPosition;_requested=null;_smoothedSnapPosition=null;_lastFreeGrid=null;return; }
        if(ChoosingDestination)return;
        if(!Current || Preview is not {IsValid:true})
        {Feedback=!Current?"WAIT FOR PLACEMENT CHECK":FailureReason(snapshot);return;}
        _pending=request;_awaiting=true;_correlation=default;
        Feedback="CONVEYOR REQUEST PENDING";
    }
    public bool TryTakeRequest(out ConveyorBuildRequest request)
    {request=_pending??default;bool found=_pending.HasValue;_pending=null;return found;}
    public void ObserveSubmission(PlayerCommandSubmissionReceipt? receipt,PresentationInteractionState interaction)
    {
        if(!_awaiting || _correlation.IsSpecified)return;
        if(receipt is {Accepted:true,Kind:PlayerCommandKind.ConveyorConstruction} value && value.SessionId==_session)
        {_correlation=value.CorrelationId;return;}
        _awaiting=false;_requested=null;Feedback="CONVEYOR REQUEST NOT SUBMITTED";interaction.SetConveyorRequest(null);
    }
    public void ObserveResult(in PlayerCommandResultReadModel result,PresentationInteractionState interaction)
    {
        if(!_awaiting || result.SessionId!=_session || !_correlation.IsSpecified || result.CorrelationId!=_correlation)return;
        CompleteRequest(result.State==PlayerCommandFeedbackState.Accepted?"CONVEYOR CHANGE ACCEPTED":Explain(result.ConveyorResult),interaction);
    }
    /// <summary>An accepted request counts as planned while no tick can answer it.</summary>
    public void ContinueWhilePaused(PresentationInteractionState interaction)
    {
        if(_awaiting && _correlation.IsSpecified)CompleteRequest("CONVEYOR CHANGE PLANNED",interaction);
    }
    private void CompleteRequest(string feedback,PresentationInteractionState interaction)
    {
        _awaiting=false;_correlation=default;_requested=null;_anchor=null;_anchorPointer=null;Current=false;Preview=null;
        Feedback=feedback;
        _sourcePort=default;_firstEndpoint=null;_firstEndpointTick=default;
        interaction.SetConveyorRequest(null);
    }
    public PlacementContextFeedbackView Context(PresentationSnapshot? snapshot)
    {
        string controls=Module==ConveyorModule.Route?$"T{Tier} / TAB BEND / T TIER / RMB CANCEL":
            $"T{Tier} / Q E ROTATE / T TIER / RMB CANCEL";
        if (_snapWarning != ConveyorSnapFailure.None)
            return new(PlacementContextState.Invalid,"CONVEYOR",SnapWarning(),controls,
                SessionId:snapshot?.SessionId??default,Tick:snapshot?.Tick??default);
        string portInformation = string.Empty;
        bool factsCurrent = snapshot is { SessionId.IsSpecified: true } && snapshot.SessionId == _session && snapshot.Conveyors is { } network &&
            network.Tick == snapshot.Tick && snapshot.PlayerExperience is { IsMatchComplete: false } experience &&
            experience.Tick == snapshot.Tick;
        if (Edit == ConveyorEdit.Build && factsCurrent)
        {
            portInformation = ConveyorPortText.Flow(Module, Orientation, XFirst);
            if (Module is not (ConveyorModule.Support or ConveyorModule.RaisedSupport or ConveyorModule.Endcap))
                portInformation = $"CARRIES {snapshot!.Conveyors!.BeltMaterials} / {portInformation}";
            if (_snappedEndpoint is { } socket && _endpointTick == snapshot!.Tick)
                portInformation = $"{(socket.Input ? "IN ACCEPTS" : "OUT CARRIES")} {socket.Materials} / FLOW {ConveyorPortText.Direction(socket.Facing, socket.Input)}";
        }
        if(!_anchor.HasValue && Module==ConveyorModule.Route && Edit==ConveyorEdit.Build && !_awaiting)
            return new(PlacementContextState.Pending,"CONVEYOR",_snappedEndpoint.HasValue?
                (_snappedEndpoint.Value.Input ? "INPUT SNAPPED / CLICK TO START" : "OUTPUT SNAPPED / CLICK TO START")
                :"SELECT INPUT OR OUTPUT / SHIFT FOR DUAL-ROLE INPUT",controls,
                SessionId:snapshot?.SessionId??default,Tick:snapshot?.Tick??default,PortInformation:portInformation);
        if(ChoosingDestination)
            return new(PlacementContextState.Pending,"CONVEYOR",
                _firstEndpoint is { Input: true }
                    ? "SELECT COMPATIBLE OUTPUT / MATERIAL FLOW OUTPUT TO INPUT"
                    : "CHOOSE INPUT / CLICK BUILDING OR BELT INPUT",controls,
                SessionId:snapshot?.SessionId??default,Tick:snapshot?.Tick??default,PortInformation:portInformation);
        string reason=_awaiting?"REQUEST PENDING":!Current?"CHECKING PLACEMENT":Preview is {} p?
            p.IsValid?(Edit == ConveyorEdit.Remove
                ? CargoPreview(p) + " / CLICK TO REMOVE"
                : $"READY / {p.Steel:0} STEEL / "+(_snappedEndpoint.HasValue?"SNAPPED / CLICK TO BUILD":"CLICK TO BUILD")):
                FailureReason(snapshot):"CHOOSE START AND END";
        IReadOnlyList<PlayerActionResourceAmount>? costs=Preview is {} plan && Edit != ConveyorEdit.Remove?
            new[]{new PlayerActionResourceAmount(ResourceIds.Steel,"Steel",plan.Steel,snapshot?.Conveyors?.AvailableSteel??0)}:null;
        return new(_awaiting || !Current?PlacementContextState.Pending:Preview?.IsValid==true?
            PlacementContextState.Valid:Preview?.Failure==ConveyorFailure.InsufficientStock?
            PlacementContextState.MissingMaterials:PlacementContextState.Invalid,"CONVEYOR",reason,controls,costs,
            snapshot?.SessionId??default,snapshot?.Tick??default,portInformation);
    }
    private static bool AnchorIsCurrent(PresentationSnapshot? snapshot, PlayerId owner, ConveyorEndpoint first)
    {
        if (snapshot is not { SessionId.IsSpecified: true, Conveyors: { } network,
                PlayerExperience: { IsMatchComplete: false } experience } ||
            experience.Player != owner || experience.Tick != snapshot.Tick || network.Tick != snapshot.Tick)
            return false;
        bool visible = false;
        foreach (ref readonly InstanceCore instance in snapshot.Instances.Cores)
            if (instance.Entity == first.Source && OperationsWorldOverlay.IsOwnedVisible(instance, owner))
            { visible = true; break; }
        if (!visible) return false;
        Vector3 physical = first.Position + Vector3.UnitY * 5.8f;
        if (first.Building.IsValid)
            return network.Ports.Any(port => port.Building == first.Building &&
                port.Owner == owner && port.Key == first.SocketKey && port.Input == first.Input &&
                (!port.Adaptable || port.Status == ConveyorPortState.Free) &&
                Vector3.DistanceSquared(port.Position, physical) < .0004f &&
                Vector3.Dot(port.Facing, first.Facing) > .999f);
        foreach (ConveyorOwnedPiece piece in network.Pieces)
        {
            if (piece.Entity != first.Source || piece.Piece.Owner != owner ||
                piece.Status == ConveyorLinkStatus.Destroyed) continue;
            ConveyorSocket[] sockets = piece.Piece.Placement.Sockets;
            if (first.SocketOrdinal < 0 || first.SocketOrdinal >= sockets.Length) return false;
            ConveyorSocket socket = sockets[first.SocketOrdinal];
            return socket.Input == first.Input &&
                Vector3.DistanceSquared(socket.Position, physical) < .0004f &&
                Vector3.Dot(socket.Facing, first.Facing) > .999f;
        }
        return false;
    }

    private string SnapWarning() => _snapWarning switch
    {
        ConveyorSnapFailure.Ambiguous => "AMBIGUOUS SOCKET / SEPARATE OVERLAPPING CONNECTIONS",
        ConveyorSnapFailure.Blocked => "PORT BLOCKED / CHOOSE A FREE IN OR OUT POSITION",
        _ => "INCOMPATIBLE SOCKET / CHECK FLOW DIRECTION AND TIER"
    };

    private bool ChoosingDestination => Edit==ConveyorEdit.Build && Module==ConveyorModule.Route && !_awaiting &&
        _anchor.HasValue && (_anchorPointer.HasValue ||
            _requested is {} request && Vector3.DistanceSquared(request.Start,request.End)<.0004f);
    private string FailureReason(PresentationSnapshot? snapshot) => Preview?.Failure==ConveyorFailure.InsufficientStock && Preview is {} plan?
        $"NEED {plan.Steel:0} STEEL / AVAILABLE {snapshot?.Conveyors?.AvailableSteel??0:0}":ExplainPlan(Preview);
    private static string ExplainPlan(ConveyorPlan? plan) => plan?.Obstruction switch
    {
        ConveyorObstruction.Building=>"BUILDING BLOCKS ROUTE / MOVE END OR CHANGE BEND",
        ConveyorObstruction.Conveyor=>"BELT BLOCKS ROUTE / SNAP TO AN IN OR OUT PORT",
        ConveyorObstruction.VehicleOrObject=>"VEHICLE OR OBJECT BLOCKS ROUTE / CLEAR MARKED AREA",
        ConveyorObstruction.LoadingLane=>"SUPPORT BLOCKS LOADING LANE / MOVE ROUTE",
        _=>Explain(plan?.Failure??ConveyorFailure.InvalidRequest)
    };
    public void Draw(DebugDraw draw)
    {
        if(!IsActive)return;
        draw.Enabled=true;
        if (_snapWarning != ConveyorSnapFailure.None)
        {
            if (_pointerTarget is { } warningPoint)
                draw.Label(warningPoint + Vector3.UnitY * 10,SnapWarning(),new(1,.3f,.2f,1));
            return;
        }
        if(_snappedEndpoint is {} endpoint)
        {
            Vector3 socket=endpoint.Position+Vector3.UnitY*5.8f;
            draw.Circle(socket,1.6f,new(1,1,1,1),16);
            if (_smoothedSnapPosition is { } smooth && Vector3.DistanceSquared(smooth,socket)>.01f)
            {
                draw.Circle(smooth,.85f,new(.7f,.85f,1,.55f),12);
                draw.Line(smooth,socket,new(.7f,.85f,1,.45f));
            }
            draw.Label(socket+Vector3.UnitY*3,Current && Preview is { IsValid:false }
                ? "SNAP BLOCKED" : endpoint.Input?"INPUT SNAPPED":"OUTPUT SNAPPED",new(1,1,1,1));
        }
        if(Preview is null || Edit==ConveyorEdit.Build && Module==ConveyorModule.Route && (!_anchor.HasValue || ChoosingDestination))return;
        Vector4 color=Current && Preview.IsValid?new(.15f,1,.35f,1):new(1,.2f,.15f,1);
        Vector3? label=Preview.FailurePosition is {} failed?failed+Vector3.UnitY*4:
            _pointerTarget.HasValue?_pointerTarget.Value+Vector3.UnitY*10:
            Preview.Pieces.Count>0?Preview.Pieces[0].Bounds.Center:null;
        if(Current && !Preview.IsValid && Preview.FailurePosition is {} failure)
            draw.Circle(failure,2.5f,color,16);
        if(label is {} position)draw.Label(position,
            !Current?"CHECKING PLACEMENT":Preview.IsValid?(Edit == ConveyorEdit.Remove
                ? CargoPreview(Preview) : $"READY / {Preview.Steel:0} STEEL") :
            Preview.Failure==ConveyorFailure.InsufficientStock?$"NEED {Preview.Steel:0} STEEL / AVAILABLE {_availableSteel:0}":ExplainPlan(Preview),color);
        foreach(var part in Preview.Pieces)
        {
            draw.Box(part.Bounds,color);
            foreach(var socket in part.Sockets)
                ConveyorNetworkOverlay.DrawSocket(draw,socket.Position,socket.Facing,socket.Input);
        }
    }
    private static string CargoPreview(ConveyorPlan plan)
    {
        if (plan.CargoRecovery.Length == 0) return "EMPTY BELT / NO CARGO REFUND";
        string recovered = string.Join(", ", plan.CargoRecovery.Select(item =>
            $"{item.Recovered:0.##} {CargoName(item.ResourceId)}"));
        return $"50% CARGO SAVED: {recovered} / 50% LOST / NO STEEL REFUND";
    }

    private static string CargoName(ResourceId resource) =>
        resource == ResourceIds.FerrousOre ? "ORE" :
        resource == ResourceIds.Silicates ? "SILICATES" :
        resource == ResourceIds.Steel ? "STEEL" :
        resource == ResourceIds.Electronics ? "ELECTRONICS" :
        resource == ResourceIds.Ammunition ? "AMMO" :
        resource == ResourceIds.Volatiles ? "VOLATILES" :
        resource == ResourceIds.Fuel ? "FUEL" :
        resource == ResourceIds.RareElements ? "RARE ELEMENTS" : "RESOURCE";

    public static string Explain(ConveyorFailure failure)=>failure switch
    {
        ConveyorFailure.None=>"READY",ConveyorFailure.LimitReached=>"INFRASTRUCTURE LIMIT: REMOVE UNUSED PARTS",ConveyorFailure.Terrain=>"TERRAIN EXCEEDS SUPPORT OR SLOPE LIMITS / CHANGE ROUTE",
        ConveyorFailure.SupportOnRoad=>"SUPPORT BLOCKS ROAD / MOVE THE ROUTE",
        ConveyorFailure.OutsideBuildArea=>"OUTSIDE OWN BUILD AREA / MOVE CLOSER TO BASE",ConveyorFailure.Obstructed=>"BLOCKED BY BUILDING, VEHICLE OR BELT / MOVE ROUTE",
        ConveyorFailure.InsufficientStock=>"NOT ENOUGH STEEL IN COMMAND CORE",
        ConveyorFailure.PortMismatch=>"PORTS DO NOT ALIGN / MATCH TIER AND IN-OUT DIRECTION",
        ConveyorFailure.Occupied=>"RESERVED CARGO MUST BE RELEASED / LOADED REPLACEMENTS NEED AN EMPTY BUFFER",
        ConveyorFailure.RecoveryFull=>"RECOVERY STORAGE FULL / FREE OWN STORAGE CAPACITY",
        ConveyorFailure.NotOwned=>"OWN INFRASTRUCTURE ONLY",
        ConveyorFailure.UnsupportedTier=>"ONLY TIERS 0 AND 1 / RAMPS AND OVERPASS FROM TIER 0",
        ConveyorFailure.RouteTooLong=>"ROUTE MUST BE 4 TO 256 METRES",
        ConveyorFailure.InvalidSource=>"OWN COMPLETED COMMAND CORE WITH STOCK REQUIRED",
        ConveyorFailure.TargetUnavailable=>"POINT AT OWN CONVEYOR",ConveyorFailure.InvalidRequest=>"INVALID EDIT / CHECK PART AND REPAIR STATE",
        ConveyorFailure.MatchUnavailable=>"MATCH UNAVAILABLE / RESUME AN ACTIVE MATCH",_=>"CONVEYOR CHANGE UNAVAILABLE"
    };
}
