using System.Net;
using Sacred.Assets.World;
using Sacred.Core.GameBin.Scripts;
using Sacred.Network.Admission;
using Sacred.Network.Connection;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Networking;

public sealed partial class WorldHostInitializationSession
{
    private bool _initialInventoryModeSent;

    public static WorldHostInitializationSession OpenSavedCharacter(string installation, SacredCampaignFiles campaign,
        int selection, string host, int port, Action<string> log, CancellationToken cancellationToken = default) =>
        OpenSavedCharacter(installation, campaign, selection, host, port, GoldConnectionMode.LowBandwidth, log, cancellationToken);

    public static WorldHostInitializationSession OpenSavedCharacter(string installation, SacredCampaignFiles campaign,
        int selection, string host, int port, GoldConnectionMode mode, Action<string> log, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(campaign);
        cancellationToken.ThrowIfCancellationRequested();
        var source = WorldHostSavedCharacterSource.ReadSelected(installation, selection);
        var hero = source.Profile;
        _ = GoldConnectionModes.Label(mode);
        var parameters = GoldFirstContactParameters.ForLanGameServer(hero.Name, checked((byte)selection), mode);
        var contact = GoldFirstContact.Create(hero.Profile, parameters, GoldLanCompatibility.Read(installation));
        var bound = SacredWorldTriggerArchive.Load(Path.Combine(installation, "World", "Triggers.PAK")).Header.TriggerCount;
        return StartSavedCharacter(source, new(), host, port, contact, bound,
            (state, remote, token) => WorldHostStartupDiscovery.SeedAsync(installation, remote, contact.Version, state, log, token), log, cancellationToken);
    }
    public static WorldHostInitializationSession StartSavedCharacter(WorldHostSavedCharacterSource source,
        GoldGameConnection connection, string host, int port, GoldFirstContact contact, uint authoredTriggerBound,
        Func<GoldSessionState, IPEndPoint, CancellationToken, Task> seedSession, Action<string> log,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.Records.Profile.SequenceEqual(contact.Profile))
            throw new InvalidDataException("Host character source must match the actual FIRSTCONTACT profile.");
        var session = Start(connection, host, port, contact, authoredTriggerBound, seedSession, log, cancellationToken);
        session.SelectedCharacter = source;
        session.StartupRequest = WorldHostStartupRequest.FreshWorld;
        return session;
    }

    /// <summary>Prepare original source data before native actor restoration and
    /// script execution. The native inventory-mode notification precedes actor publication.</summary>
    public async Task<WorldHostCharacterPreparation> PrepareCharacterAsync(CancellationToken cancellationToken = default)
    {
        await WaitForReservationsAsync(cancellationToken).ConfigureAwait(false);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, cancellationToken);
        await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            RequireCurrent();
            if (_minimalUpload is not null) throw new InvalidOperationException("The minimal host upload owns character publication.");
            if (Character?.HeroConstruction.RuntimePublication is not null) return Character;
            var source = SelectedCharacter ?? throw new InvalidOperationException("No selected saved-character source on this diagnostic connection.");
            if (_startupAttempted) throw new InvalidOperationException("Character import must precede StartCode and its shared reference allocations.");
            SetPhase(WorldHostInitializationPhase.PreparingCharacter);
            try
            {
                var flags = Replicas.Session.GameFlags ?? throw new InvalidOperationException("Character entry requires actual session flags.");
                var levelMode = Replicas.Session.NativeControlWord ?? throw new InvalidOperationException("Character entry requires the received native level-mode word.");
                Character ??= new(source, Admission.PlayerSlot, References, flags, levelMode, () => IsCurrent && Character is not null);
                await Character.HeroConstruction.PrepareModelAsync(source.Installation, Character.AnimationRequest,
                    () => IsCurrent && Character is not null, linked.Token).ConfigureAwait(false);
                RequireCurrent();
                Character.RestoreCharacterAndItems();
                await SendInitialInventoryModeAsync(Character.HeroConstruction, linked.Token).ConfigureAwait(false);
                Character.PrepareWorldEntry();
            }
            catch
            {
                // A failed/cancelled model read can retry on the same factory
                // and reference plan. Do not allocate saved objects again.
                SetPhase(Character is null ? WorldHostInitializationPhase.ReservationsAvailable : WorldHostInitializationPhase.WaitingForActorBinding);
                throw;
            }
            RequireCurrent();
            SetPhase(WorldHostInitializationPhase.WaitingForActorBinding);
            WorldHostCharacterDiagnostics.LogPrepared(Character, References.Available, _log);
            return Character;
        }
        finally { _gate.Release(); }
    }

    private async Task SendInitialInventoryModeAsync(WorldHostHeroConstruction hero, CancellationToken token)
    {
        if (_initialInventoryModeSent || hero is not
            { PrimaryInventoryModeCleared: true, InventoryBinding.Primary.Inventory: { InventoryId: <= 17 } primary })
            return;

        RequireCurrent();
        try
        {
            await _connection.SendAsync(GoldInventoryCodec.CreateFlags(Admission.PlayerSlot, primary.InventoryId, primary.Flags),
                token).ConfigureAwait(false);
            _initialInventoryModeSent = true;
            _log($"Host primary inventory mode: sent 0x123 for inventory {primary.InventoryId}, flags 0x{primary.Flags:X4}.");
        }
        catch
        {
            // A retry cannot determine whether a failed send already reached the server.
            _stop.Cancel();
            _connection.Stop();
            throw;
        }
    }
}
