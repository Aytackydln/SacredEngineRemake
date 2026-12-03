namespace Sacred.Core.Pax.Hero.Objects;

/// <summary>Current-format file method 0x54B3D0, independent of the packet method 0x54BC70.</summary>
public static class SacredSavedCreatureLayout
{
    public const int MarkerOffset = 247;
    public const int BlockFCOffset = 251;
    /// <summary>Native +FC current AI mode. POPUP 54CBB0 sets mode 10/state 5,
    /// targets the hero reference at +100, and writes argument +104 = 1.
    /// This is separate from the thinking KI selector at native +25F.</summary>
    public const int KiModeOffset = BlockFCOffset;
    /// <summary>Native +0xFE: 0x59F580 sets this word to 1 when +0xFC/+0xFE are both zero.</summary>
    public const int KiInitializationStateOffset = BlockFCOffset + 2;
    public const int Block150Offset = 335;
    public const int EiModeOffset = Block150Offset;
    /// <summary>Packed native +0x174 control copied into Gold movement message prefixes.</summary>
    public const int MovementControlOffset = Block150Offset + 0x24;
    /// <summary>Nineteen native reference words in SacredCreatureEquipmentSlot order;
    /// live storage begins at creature +0x1A4. Native slot selection is 0x54ACC0.</summary>
    public const int EquipmentOffset = 419;
    public const int EquipmentCount = 19;
    /// <summary>Native +0x1EC (last equipment word): 8054D0 follows this creature reference for sector context when base flag 2 is set and its own sector is zero.</summary>
    public const int SectorContextReferenceIndex = 18;
    public const int SectorContextReferenceOffset = EquipmentOffset + SectorContextReferenceIndex * 4;
    // Gold 0x401AE0 binds native slot 12 to L Hand/Forearm and 13 to R Hand/Forearm.
    public const int LeftHandEquipmentIndex = 12;
    public const int RightHandEquipmentIndex = 13;
    public const int LeftHandEquipmentOffset = EquipmentOffset + LeftHandEquipmentIndex * 4;
    public const int RightHandEquipmentOffset = EquipmentOffset + RightHandEquipmentIndex * 4;
    public const int Block1F0Offset = 495;
    /// <summary>Native +1F0 class index used by the 16-by-16 hostility table (Gold 42363C).</summary>
    public const int RelationClassOffset = Block1F0Offset;
    /// <summary>Native +251 owner reference used by owned-creature team relationships (4234EB).</summary>
    public const int OwnerReferenceOffset = Block1F0Offset + 0x61;
    /// <summary>Native +0x25F saved equipment-selection word.</summary>
    public const int EquipmentSelectorOffset = Block1F0Offset + 0x6F;
    /// <summary>Native +0x261 saved spell-selector parameter.</summary>
    public const int SpellParameterOffset = Block1F0Offset + 0x71;
    public const int SpellSelectorOffset = Block1F0Offset + 0xC6;
    /// <summary>Native +0x2B7 flags; CalcResults clears bit 0x40 before equipment traversal.</summary>
    public const int Flags2B7Offset = Block1F0Offset + 0xC7;
    /// <summary>Native +20C health-display seconds. Hover raises it to one second (61258A).
    /// A player-sourced attack sets the defender's clock to seven seconds (56B610).
    /// Creature update decrements it (537ECD). This field is absent from the network prefix.</summary>
    public const int HealthDisplaySecondsOffset = Block1F0Offset + 0x1C;
    /// <summary>Native +0x1F8 locomotion selector: 1 walking, 2 running (Gold Shift-key producer 0x4F5193).</summary>
    public const int LocomotionActionOffset = Block1F0Offset + 8;
    /// <summary>Native +0x1FC flags. Fresh-world saved loading sets bit 0x10
    /// when 63B540 reports an incomplete saved-sector-state vector (606C2D).
    /// The adjacent +0x1FE auxiliary reference is a separate ushort.</summary>
    public const int Flags1FCOffset = Block1F0Offset + 12;
    public const ushort PartialWorldStateFlag = 0x10;
    /// <summary>Native +0x1FE ushort auxiliary physical-object reference.
    /// Gold 5568B0 refreshes/removes the resolved cObject3D; C0 queries its
    /// presence with action 0x24 before action 0x23. Exact visual role is unresolved.</summary>
    public const int AuxiliaryPhysicalReferenceOffset = Block1F0Offset + 14;
    /// <summary>Native +0x235 twelve-byte secondary animation-control token.
    /// Gold 555C1D passes it to 4047D0 on model disable. Raw saved words are
    /// not valid cross-process SDK handles; the supported host path requires zero.</summary>
    public const int SecondaryAnimationControlOffset = Block1F0Offset + 0x45;
    public const int Word200Offset = 511;
    /// <summary>Native +0x200 sleep flag, set by NW_CREATURE_SLEEP and cleared by the
    /// original wake path. The same flag word is retained in the saved creature prefix.</summary>
    public const uint SleepingFlag = 0x00040000;
    /// <summary>Native +0x200 fight-mode bit; CREATURE_UPDATE_FIGHTMODE changes only this bit.</summary>
    public const uint FightModeFlag = 0x00008000;
    /// <summary>Signed native +0x245 dialog selector, updated by Gold 0x5498F0.</summary>
    public const int DialogIndexOffset = Block1F0Offset + 0x55;
    /// <summary>Native +0x249 interpreter group. CreateNPC registers the reference
    /// in the group map, then writes this word at Gold 0x483A4B.</summary>
    public const int ScriptGroupOffset = Block1F0Offset + 0x59;
    /// <summary>Gold 0x539531 suppresses the automatic clearing of SleepingFlag while this bit is set.</summary>
    public const uint SleepWakeSuppressedFlag = 0x00020000;
    /// <summary>Native +0x204/+0x208: AI tick interval and elapsed seconds (Gold 0x537F3A).</summary>
    public const int ThinkIntervalOffset = Block1F0Offset + 0x14;
    public const int ThinkElapsedOffset = Block1F0Offset + 0x18;
    /// <summary>Native +0x2C9 float, multiplied into action-animation speed at Gold 0x544C0B.
    /// Also multiplies movement percentage before base walk/run rates (Gold 0x4F761B).
    /// Shared file prefix is copied by GoldSavedCreatureStateImporter.</summary>
    public const int AnimationSpeedMultiplierOffset = Block1F0Offset + 0xD9;
    /// <summary>Native +0x2B9, copied from base +0x18 by CreateNPC at
    /// 0x4833EF..0x483411: original script placement (sector, X/Y, surface).
    /// Quest entry 46C3E6..46C420 refreshes it from the current hero position
    /// for the native active-connection/session flag gate. Stored as a padded
    /// 16-byte native position; serialized by the file prefix.</summary>
    public const int ScriptInitialPositionOffset = Block1F0Offset + 0xC9;
    public const int Block2EDOffset = 748;
    public const int Block2EDSize = 173;
    // Native +0x2ED is an action bank. During path movement its first 128 bytes
    // hold signed XY pairs; +0x36D/+0x371 hold the current index and count.
    // Other actions reuse this bank; these names do not classify every save as a path.
    public const int MovementPathOffset = Block2EDOffset;
    public const int MovementPathPointSize = 8;
    public const int MovementPathStorageSize = 128;
    public const int MovementPathIndexOffset = Block2EDOffset + MovementPathStorageSize;
    public const int MovementPathCountOffset = MovementPathIndexOffset + 4;
    /// <summary>Gold 0x4F75F0: integer native units per second after stat, actor and GameSpeed factors.</summary>
    public const int MovementSpeedOffset = Block2EDOffset + 136;
    /// <summary>Gold 0x5953EB: Q16 fractional distance carried between movement ticks.</summary>
    public const int MovementDistanceFractionOffset = Block2EDOffset + 140;
    /// <summary>Gold 0x59561E: signed Q10 X/Y remainders carried between ticks.</summary>
    public const int MovementRemainderXOffset = Block2EDOffset + 144;
    public const int MovementRemainderYOffset = Block2EDOffset + 148;
    /// <summary>Native +0x385 clock stored by the movement producer.</summary>
    public const int MovementLastClockOffset = Block2EDOffset + 152;
    /// <summary>Native +0x389 float seconds accumulated by path playback.</summary>
    public const int MovementElapsedOffset = Block2EDOffset + 156;
    // Native movement producer 0x4F4770 stores its desired X/Y at +0x391/+0x395.
    public const int MovementTargetXOffset = Block2EDOffset + 164;
    public const int MovementTargetYOffset = Block2EDOffset + 168;
    public const int Word570Offset = 921;
    /// <summary>Gold 0x43C0D0: linked horse on a rider, linked rider on a horse (native +0x570).</summary>
    public const int MountPartnerReferenceOffset = Word570Offset;
    public const int Word574Offset = 925;
    public const int Word578Offset = 927;
    public const int ReservedOffset = 931;
    public const int ValuesOffset = 945;
    public const uint HeroAttachmentFlag = 0x40;
    public const int HeroAttachmentSize = 444;
    public const int Record9Size = 9;
    public const int Record68Size = 68;
}
