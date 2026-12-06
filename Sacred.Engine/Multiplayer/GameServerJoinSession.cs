using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.Pak.Creature;
using Sacred.Core.Pak.Items;
using Sacred.Core.Pax.Hero;
using Sacred.Core.Runtime;
using Sacred.Core.World;
using Sacred.GameplayHost;
using Sacred.GameplayHost.Networking;
using Sacred.Network.Admission;
using Sacred.Network.Gameplay;
using Sacred.Particles;
using Sacred.World.Networking;

namespace Sacred.Engine.Multiplayer;

/// <summary>Advances the saved-character join until the bound scene can announce peer readiness.</summary>
internal sealed class GameServerJoinSession
{
    private enum JoinPhase
    {
        Loading, AwaitingAdmission, UploadingFirstHostWorld, AwaitingParticipantApproval,
        AwaitingParticipantWorld, BindingFirstHostScene, BindingParticipantScene,
        SendingPeerReadiness, Ready, Failed
    }

    private sealed record JoinData(GoldFirstContact Contact, SacredSavedCharacterRecords Source, SacredSectorIndex Sectors,
        IReadOnlyDictionary<uint, SacredCreatureClass> Classes, IReadOnlyDictionary<uint, uint> Resources);

    private readonly GameServerClientController _client;
    private readonly string _endpoint;
    private readonly int _selection;
    private readonly Task<JoinData> _load;
    private JoinData _data = null!;
    private Task? _ready;
    private Task? _hostJoin;
    private readonly Task<IReadOnlyDictionary<uint, SacredItemCategory>> _categories;
    private readonly string _folder;
    private Task<WorldCampaignScripts>? _scriptLoad;
    private Task<WorldCreatureConstructionAssets>? _constructionLoad;
    private WorldParticipantSectorExecutor? _sectorWork;
    private SacredNetworkWorldBinding? _patchWorld;
    public void SetSectorPatchWorld(SacredNetworkWorldBinding world)
    {
        _patchWorld = world;
        if (_client.IsAssignedFirstHost) _client.ApplyHostSectorPatches = world.TryApplySectorPatches;
        if (_sectorWork is not null) _sectorWork.ApplySectorPatches = world.TryApplySectorPatches;
    }
    public SacredParticleQuality ParticleQuality { get; set; } = SacredParticleQuality.High;
    public string SectorWorkStatus => _sectorWork?.Status ?? "sector executor not loaded";
    private JoinPhase _phase = JoinPhase.Loading;
    private DateTime _lastAdvance = DateTime.UtcNow;
    public bool IsFinished => _phase is JoinPhase.Failed or JoinPhase.Ready;
    public bool IsReady => _phase == JoinPhase.Ready;
    public string Status { get; private set; } = "loading original saved character and LAN compatibility";
    public GoldConnectionMode ConnectionMode { get; }

    public void AdvanceGameplay(float deltaSeconds)
    {
        if (IsReady) _sectorWork?.AdvanceGameplay(deltaSeconds);
    }

    public GameServerJoinSession(GameServerClientController client, string folder, string endpoint, int selection)
        : this(client, folder, endpoint, selection, GoldConnectionMode.LowBandwidth) { }

    public GameServerJoinSession(GameServerClientController client, string folder, string endpoint, int selection, GoldConnectionMode connectionMode)
    {
        _ = GoldConnectionModes.Label(connectionMode);
        ConnectionMode = connectionMode;
        if (client.IsConnected) throw new InvalidOperationException("Disconnect before joining another character.");
        if (selection is < 1 or > 8) throw new ArgumentOutOfRangeException(nameof(selection));
        (_client, _endpoint, _selection) = (client, endpoint, selection);
        _folder = folder;
        _categories = Task.Run<IReadOnlyDictionary<uint, SacredItemCategory>>(() => GameServerCreatureClasses.ReadObjectCategories(folder));
        _load = Task.Run(() =>
        {
            var compatibility = GoldLanCompatibility.Read(folder);
            var hero = SacredHeroPaxProfile.ReadSelected(folder, selection);
            var source = GameServerSavedCharacterReader.Read(folder, selection);
            GoldSavedCharacterImportPreparation.ValidateObjectPhysicalImports(source);
            var parameters = GoldFirstContactParameters.ForLanGameServer(hero.Name, (byte)selection, connectionMode);
            var contact = GoldFirstContact.Create(hero.Profile, parameters, compatibility);
            return new JoinData(contact, source, SacredSectorIndex.Read(Path.Combine(folder, "World", "sectors.keyx")),
                GameServerCreatureClasses.Read(folder), GameServerCreatureClasses.ReadObjectResources(folder));
        });
        EngineLog.WriteLine($"Network join: {Status}; {GoldConnectionModes.Label(ConnectionMode)} (native setting {(byte)ConnectionMode}).");
    }

    public void Update(Func<GoldWorldReplica, bool> bindScene, Func<bool> sceneReady)
    {
        if (_phase == JoinPhase.Failed) return;
        try
        {
            UpdateParticipantSectorWork();
            if (IsReady) return;
            if (_client.WorldReplicas.SectorWork.FailedCount != 0)
                throw new InvalidOperationException(_client.WorldReplicas.SectorWork.Work.Values.First(work => work.State == GoldSectorWorkState.Failed).Error);
            if (_sectorWork?.PendingRegion is not null || _sectorWork?.PendingPopulation is not null)
            {
                _lastAdvance = DateTime.UtcNow;
                Status = "waiting for native sector work: " + _sectorWork.Status;
            }
            if (DateTime.UtcNow - _lastAdvance > TimeSpan.FromSeconds(90))
                throw new TimeoutException("No join progress for 90 seconds. Disconnect and check the server/world diagnostics before retrying.");
            switch (_phase)
            {
                case JoinPhase.Loading when _load.IsCompleted && _categories.IsCompleted:
                    ConnectAndConfigureWorld();
                    break;
                case JoinPhase.AwaitingAdmission when _client.IsAssignedFirstHost:
                    _hostJoin = _client.BeginFirstHostJoin(WorldHostSavedCharacterSource.ReadSelected(_folder, _selection));
                    Advance(JoinPhase.UploadingFirstHostWorld, "initializing and uploading the first-host world");
                    break;
                case JoinPhase.AwaitingAdmission when _client.PlayerSlot != 0 &&
                    _client.GrantedReferenceCount >= _data.Source.Objects.Records.ToArray().Count(record => !record.IsEmpty):
                    _client.EndHostAdmissionTracking();
                    _client.StageCharacterReferences(_selection, _data.Source);
                    _client.StartCharacterUpload();
                    Advance(JoinPhase.AwaitingParticipantApproval, "waiting for native participant approval");
                    break;
                case JoinPhase.AwaitingParticipantApproval when _client.IsParticipantWorldApproved && _client.IsParticipantUploadComplete &&
                    _client.WorldReplicas.LocalPlayerSlot != 0:
                    RequestParticipantWorld();
                    break;
                case JoinPhase.AwaitingParticipantWorld when _client.WorldReplicas.Sectors.Count > 0:
                    if (!_client.WorldReplicas.WorldBanks.IsComplete || !bindScene(_client.WorldReplicas)) break;
                    Advance(JoinPhase.BindingParticipantScene, "native script/world banks received; loading server world into the scene");
                    break;
                case JoinPhase.BindingParticipantScene when sceneReady():
                    if (_sectorWork is null || !_client.WorldReplicas.SectorWork.IsComplete) break;
                    SendPeerReadiness("sending native peer readiness after local model binding");
                    break;
                case JoinPhase.SendingPeerReadiness when _ready!.IsCompleted:
                    CompletePeerReadiness();
                    break;
                case JoinPhase.UploadingFirstHostWorld when _hostJoin!.IsCompleted:
                    _hostJoin.GetAwaiter().GetResult();
                    if (!_client.IsConnected) throw new InvalidOperationException("Host connection ended before scene entry.");
                    if (!_client.IsWorldApproved || !_client.WorldReplicas.SectorInterest.IsConfirmed ||
                        !bindScene(_client.WorldReplicas)) break;
                    Advance(JoinPhase.BindingFirstHostScene, "first-host upload approved, loading confirmed terrain");
                    break;
                case JoinPhase.BindingFirstHostScene when sceneReady():
                    SendPeerReadiness("sending first-host peer readiness after local model binding");
                    break;
            }
            if (_phase != JoinPhase.Loading && !IsFinished && !_client.IsConnected)
                throw new InvalidOperationException("Connection ended during join: " + _client.Status);
        }
        catch (Exception error)
        {
            _phase = JoinPhase.Failed;
            Status = "failed: " + error.Message;
            _client.TrySetOption("server", "disconnect", out _);
            EngineLog.WriteLine($"Network join {Status}.");
        }
    }

    private void ConnectAndConfigureWorld()
    {
        _data = _load.GetAwaiter().GetResult();
        _client.SetFirstContact(_data.Contact);
        _client.TrySetOption("server", _endpoint, out var connected);
        _client.TrackHostAdmission();
        var replicas = _client.WorldReplicas;
        replicas.ConfigureCreatureClasses(_data.Classes);
        replicas.ConfigureObjectResources(_data.Resources);
        replicas.ConfigureObjectCategories(_categories.GetAwaiter().GetResult());
        replicas.MovementTriggers.ConfigureSectors(_data.Sectors);
        replicas.SpecialFx.ConfigureSectors(_data.Sectors);
        Advance(JoinPhase.AwaitingAdmission, connected + $"; saved selection {_selection}, {_data.Classes.Count} creature class definitions loaded");
    }

    private void RequestParticipantWorld()
    {
        // Gold 0x46FA88..0x46FAB5 selects the multiplayer script set from the campaign flag.
        var flags = _client.WorldReplicas.Session.GameFlags;
        var scriptSet = flags is { } gameFlags && !GoldSessionGameFlagsCodec.IsCampaignGame(gameFlags)
            ? "NetScript" : SacredCampaignFiles.DefaultDirectoryName;
        _scriptLoad = Task.Run(() => WorldCampaignScripts.Load(SacredCampaignFiles.Resolve(_folder, scriptSet)));
        _constructionLoad = Task.Run(() => WorldCreatureConstructionAssets.Load(_folder));
        _client.RequestInitialSectors(_data.Sectors);
        Advance(JoinPhase.AwaitingParticipantWorld, "waiting for native script/world banks and confirmed terrain");
    }

    private void SendPeerReadiness(string status)
    {
        _ready = _client.SendPeerReadyAsync();
        Advance(JoinPhase.SendingPeerReadiness, status);
    }

    private void CompletePeerReadiness()
    {
        _ready!.GetAwaiter().GetResult();
        _client.RetainPublishedStartupStatistics();
        if (_client.IsFirstHostApproved) _client.TrackFirstHostSectorInterest(_data.Sectors);
        Advance(JoinPhase.Ready, _client.IsFirstHostApproved
            ? $"in game as first host in slot {_client.PlayerSlot}"
            : $"in game: Sacred slot {_client.PlayerSlot}, saved selection {_selection}; connection stays open");
    }

    private void UpdateParticipantSectorWork()
    {
        if (_scriptLoad is { IsCompleted: true } scripts && _sectorWork is null && _client.WorldReplicas.LocalPlayerSlot != 0)
        {
            var campaign = scripts.GetAwaiter().GetResult();
            _sectorWork = new(_client.WorldReplicas, _data.Sectors, campaign, EngineLog.WriteLine)
            {
                NetworkSpeedSettings = _data.Contact.ConnectionSpeed,
                InitialCharacterStatistics = GoldPlayerStatisticsState.FromSavedCharacter(_data.Source),
                InitialHeroFitValues = MemoryMarshal.Read<SacredActorValuesLayout>(_data.Source.Hero.Creature.Values.Block08)
            };
            EngineLog.WriteLine($"Network participant callbacks loaded: {campaign.Files.Name}.");
            if (_patchWorld is not null) _sectorWork.ApplySectorPatches = _patchWorld.TryApplySectorPatches;
        }

        if (_sectorWork is not null && _patchWorld is not null && _constructionLoad is { IsCompleted: true } construction)
        {
            _sectorWork.ConfigurePopulation(construction.GetAwaiter().GetResult(), _client.ObjectReferences, _patchWorld, _client);
            _client.TrackParticipantSectorDeparture(_sectorWork);
            _sectorWork.ParticleQuality = ParticleQuality;
            if (_patchWorld.TerrainError is { } terrainError) throw new InvalidDataException(terrainError);
            if (_patchWorld.TerrainSettled) _sectorWork.Update();
        }
    }

    public void Cancel()
    {
        _phase = JoinPhase.Failed;
        Status = "cancelled / disconnected";
        // Loading reads only native files; observe any failure even when cancellation precedes completion.
        _ = _load.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        _ = _categories.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        if (_ready is { } ready)
            _ = ready.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        if (_scriptLoad is { } scripts)
            _ = scripts.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        if (_constructionLoad is { } construction)
            _ = construction.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        EngineLog.WriteLine($"Network join: {Status}.");
    }

    private void Advance(JoinPhase phase, string status)
    {
        _phase = phase;
        _lastAdvance = DateTime.UtcNow;
        Status = status;
        EngineLog.WriteLine($"Network join: {Status}.");
    }
}
