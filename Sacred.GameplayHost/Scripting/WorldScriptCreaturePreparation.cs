using System.Buffers.Binary;
using Sacred.Core.Pak.Creature;
using Sacred.GameplayHost.Equipment;
using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Private NPC construction and ordered publication buffers. Completion
/// of one object does not grant campaign upload, host finish or readiness.</summary>
public sealed class WorldScriptCreaturePreparation
{
    private readonly List<WorldEquipmentInitialItem> _equipment = [];
    private readonly List<GoldMessage> _publications = [];
    public WorldScriptCreaturePreparation(WorldScriptCreatureBlueprint blueprint, ushort facingDegrees)
    {
        Blueprint = blueprint;
        FacingDegrees = facingDegrees;
        Equipment = _equipment.AsReadOnly();
        Publications = _publications.AsReadOnly();
    }
    public WorldScriptCreatureBlueprint Blueprint { get; }
    public ushort FacingDegrees { get; }
    public IReadOnlyList<WorldEquipmentInitialItem> Equipment { get; }
    public IReadOnlyList<GoldMessage> Publications { get; }
    public WorldCreatureInitialActor? Actor { get; internal set; }
    public WorldEquipmentInitialItem? PendingEquipment { get; internal set; }
    public GoldCreatureState? CreatureState { get; internal set; }
    /// <summary>Shared RNG checkpoint after this NPC's complete preparation.</summary>
    public uint? RandomStateAfter { get; internal set; }
    public string Stage { get; internal set; } = "decoded";
    public bool PacketReady { get; private set; }

    internal IEnumerable<GoldMessage> CreateInitialWorldPublications()
    {
        var actor = Actor ?? throw new InvalidOperationException("Startup publication requires its constructed actor.");
        const uint dialogFlag = SacredNpcOverheadState.DialogObjectFlag;
        foreach (var message in Publications)
        {
            if (message.Opcode != 0x16f)
            {
                yield return message;
                continue;
            }

            var snapshot = (GoldObjectEvent)GoldGameEventDecoder.Decode(message);
            var flags = (snapshot.BaseState.Flags & ~dialogFlag) | (actor.Base.Flags & dialogFlag);
            if (snapshot.CreatureState!.DialogIndex == actor.DialogIndex && flags == snapshot.BaseState.Flags)
            {
                yield return message;
                continue;
            }

            // Startup may rebind dialog after CreateNPC. Initial world delivery
            // uses the resulting dialog slot and visibility bit, like Gold's join snapshot.
            var bytes = snapshot.ObjectState.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(GoldCreatureStateLayout.Word245Offset), actor.DialogIndex);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(GoldObjectStateLayout.FlagsOffset), flags);
            yield return GoldObjectStateCodec.Create(message.Opcode, message.Sender, bytes);
        }
    }

    internal void Complete(IReadOnlyList<GoldMessage> publications)
    {
        if (PacketReady || CreatureState is null || publications.Count == 0) throw new InvalidOperationException("Initial NPC publication is incomplete or already prepared.");
        _publications.AddRange(publications); PacketReady = true; Stage = "prepared";
    }
    internal void AddEquipment(WorldEquipmentInitialItem item) { _equipment.Add(item); PendingEquipment = item; }
}
