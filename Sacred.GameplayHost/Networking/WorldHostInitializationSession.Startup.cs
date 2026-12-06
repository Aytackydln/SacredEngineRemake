using Sacred.Core.GameBin.Scripts;

namespace Sacred.GameplayHost.Networking;

public sealed partial class WorldHostInitializationSession
{
    public async Task<WorldHostStartupState> InitializeAsync(string installation, SacredCampaignFiles campaign,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(campaign);
        if (SelectedCharacter is not null)
        {
            await PublishCharacterAsync(cancellationToken).ConfigureAwait(false);
            ActiveHero!.RequireCurrent();
            StartupRequest!.RequireFreshWorld();
        }
        await WaitForReservationsAsync(cancellationToken).ConfigureAwait(false);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, cancellationToken);
        await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
        var started = false;
        try
        {
            RequireCurrent();
            if (_startupAttempted || _minimalUpload is not null) throw new InvalidOperationException("Full startup requires a fresh host connection.");
            _startupAttempted = true; started = true; SetPhase(WorldHostInitializationPhase.ExecutingStartup);
            Startup = WorldHostStartupPreparation.Run(installation, campaign, Admission.PlayerSlot, Replicas, References, _log, linked.Token, ActiveHero, StartupRequest);
            RequireCurrent();
            SetPhase(Startup.Execution.StartupCompleted ? WorldHostInitializationPhase.StartupComplete : WorldHostInitializationPhase.StartupBlocked);
            _log("Host initialization retained on its live connection; full banks, callbacks, upload and actor readiness remain pending.");
            return Startup;
        }
        catch
        {
            if (started)
            {
                if (Startup is not null) Startup.Execution.IsInvalidated = true;
                SetPhase(WorldHostInitializationPhase.StartupBlocked);
            }
            throw;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Private source preparation only. Upload still requires complete
    /// callbacks, all sections/globals, actor state and reference validation.</summary>
    public async Task<bool> ContinueCampaignAsync(CancellationToken cancellationToken = default)
    {
        RequireCurrent();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, cancellationToken);
        await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            RequireCurrent();
            var complete = WorldHostCampaignContinuation.Run(this, _log, linked.Token);
            RequireCurrent();
            SetPhase(complete ? WorldHostInitializationPhase.CampaignComplete : WorldHostInitializationPhase.CampaignBlocked);
            return complete;
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<WorldHostBankSource>> PrepareBankSourcesAsync(CancellationToken cancellationToken = default)
    {
        RequireCurrent();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, cancellationToken);
        await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            RequireCurrent();
            var startup = Startup ?? throw new InvalidOperationException("No generated host startup state.");
            var work = Replicas.SectorWork;
            var completedRegions = startup.Execution.PostStartup.IsCompleted && Replicas.SectorInterest.IsConfirmed &&
                work.IsComplete && RegionInitialization is
                {
                    InitialSector.Completion.IsCompleted: true,
                    Lifecycle.HasPendingCallback: false,
                    Entry: { IsPending: false, IsEntering: false }
                } region ? region.Regions : null;
            var sources = WorldHostBankSourcePreparation.Prepare(startup, completedRegions);
            RequireCurrent();
            return sources;
        }
        finally { _gate.Release(); }
    }

    public async Task<bool?> InitializeRegionAsync(string installation, uint sector, CancellationToken cancellationToken = default)
    {
        RequireCurrent();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, cancellationToken);
        await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            RequireCurrent();
            var startup = Startup ?? throw new InvalidOperationException("No generated startup state.");
            if (!startup.Execution.StartupCompleted || startup.Execution.IsInvalidated)
                throw new InvalidOperationException("Region work requires completed valid startup.");
            RegionInitialization ??= new(installation, startup, Admission.PlayerSlot);
            var result = RegionInitialization.TryInitialize(sector, linked.Token);
            RequireCurrent();
            return result;
        }
        finally { _gate.Release(); }
    }

    public Task<bool?> InitializeSectorAsync(string installation, uint sector, CancellationToken cancellationToken = default) =>
        WorldHostSectorInitialization.RunOwnedAsync(this, _connection,installation,sector,_gate,_stop.Token,
            () => RegionInitialization ??= new(installation,Startup ?? throw new InvalidOperationException("No generated startup state."),Admission.PlayerSlot),cancellationToken);

}
