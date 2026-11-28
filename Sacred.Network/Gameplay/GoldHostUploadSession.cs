using Sacred.Network.Connection;
using Sacred.Network.Protocol;

namespace Sacred.Network.Gameplay;

/// <summary>Sends prepared first-host state and the KEYX-derived finish word in one transport transaction.
/// Completion means sent. Native approval and local sector/script readiness are separate.</summary>
public sealed class GoldHostUploadSession
{
    private readonly GoldGameConnection _connection;
    private GoldHostUploadSession(GoldGameConnection connection, Task completion)
        => (_connection, Completion) = (connection, completion);
    public Task Completion { get; }
    public bool NativeApproved => Completion.IsCompletedSuccessfully && _connection.HostUploadApproved;

    /// <summary>Wait for successful transmission and server approval on this
    /// connection. Canceling the wait leaves the upload lifetime with its owner.</summary>
    public async Task WaitForApprovalAsync(CancellationToken cancellationToken = default)
    {
        await Completion.WaitAsync(cancellationToken).ConfigureAwait(false);
        await _connection.WaitForHostUploadApprovalAsync(cancellationToken).ConfigureAwait(false);
    }

    public static GoldHostUploadSession Start(GoldGameConnection connection, GoldHostWorldUpload upload,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(upload);
        cancellationToken.ThrowIfCancellationRequested();
        var messages = upload.CreateMessages().Prepend(GoldWorldEntryCodec.CreateHostUpload(upload.PlayerSlot))
            .Append(GoldWorldEntryCodec.CreateHostStart(upload.PlayerSlot, upload.SectorTableSize)).ToArray();
        connection.ClaimWorldUpload(upload.PlayerSlot, host: true);
        return new(connection, connection.SendWorldUploadAsync(messages, cancellationToken));
    }

    /// <summary>Begin the native upload before requesting the starting neighborhood.</summary>
    public static async Task<Staged> BeginAsync(GoldGameConnection connection, byte slot, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();
        connection.ClaimWorldUpload(slot, host: true);
        await connection.SendWorldUploadAsync([GoldWorldEntryCodec.CreateHostUpload(slot)], cancellationToken).ConfigureAwait(false);
        return new(connection, slot);
    }

    public sealed class Staged
    {
        private readonly GoldGameConnection _connection;
        private readonly byte _slot;
        private readonly object _gate = new();
        private Task? _startup;
        private bool _finished;

        internal Staged(GoldGameConnection connection, byte slot) => (_connection, _slot) = (connection, slot);

        /// <summary>Send the generated startup objects in the native prefix before the first sector request.</summary>
        public Task SendStartupObjectsAsync(GoldParticipantCharacterUpload character, IReadOnlyList<GoldMessage> objects,
            IReadOnlyCollection<uint> allocatedReferences, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (character.PlayerSlot != _slot || _startup is not null || _finished)
                    throw new InvalidOperationException("Startup objects require one send in their assigned host upload before finish.");
                var messages = GoldHostWorldUpload.PrepareStartupObjects(character, objects, allocatedReferences);
                return _startup = _connection.SendWorldUploadAsync(messages, cancellationToken);
            }
        }

        /// <summary>Send the validated sector effects and banks after the caller has sent character, startup objects and interest.</summary>
        public GoldHostUploadSession Finish(GoldHostWorldUpload upload, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(upload);
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (upload.PlayerSlot != _slot || _startup?.IsCompletedSuccessfully != true || _finished)
                    throw new InvalidOperationException("The staged upload requires its original slot, completed startup publication and a single finish.");
                _finished = true;
                var suffix = upload.CreateMessages().SkipWhile(message => message.Opcode != GoldSectorInterestLayout.Opcode).Skip(1)
                    .Append(GoldWorldEntryCodec.CreateHostStart(_slot, upload.SectorTableSize)).ToArray();
                return new(_connection, _connection.SendWorldUploadAsync(suffix, cancellationToken));
            }
        }
    }
}
