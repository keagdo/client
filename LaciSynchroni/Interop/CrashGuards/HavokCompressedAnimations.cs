// Adapted from Lightless (AGPL-3.0, Copyright (c) 2026 Lightless):
// https://git.lightless-sync.org/Lightless-Sync/LightlessClient/src/branch/master/LightlessSync/Services/Animation/PapHavokRuntimeService.Rebuild.cs (layouts)

using FFXIVClientStructs.Havok.Animation.Animation;
using FFXIVClientStructs.Havok.Animation.Rig;
using FFXIVClientStructs.Havok.Common.Base.Container.Array;
using System.Runtime.InteropServices;

namespace LaciSynchroni.Interop.CrashGuards;

// Havok compressed animation layouts that FFXIVClientStructs doesn't define.
// From Lightless (Services/Animation/PapHavokRuntimeService.Rebuild.cs).

[StructLayout(LayoutKind.Explicit, Size = 0xC0)]
internal unsafe struct HkaPredictiveCompressedAnimation
{
    [FieldOffset(0x00)] public hkaAnimation Animation;
    [FieldOffset(0x48)] public hkArray<ushort> IntData;
    [FieldOffset(0x60)] public int PresenceMaskOffset;
    [FieldOffset(0x6C)] public int DynamicFloatIndicesOffset;
    [FieldOffset(0x70)] public int StaticTransformIndicesOffset;
    [FieldOffset(0x78)] public int RotationIndicesOffset;
    [FieldOffset(0x9C)] public int NumBones;
    [FieldOffset(0xA0)] public int NumFloatSlots;
    [FieldOffset(0xA4)] public int NumFrames;
    [FieldOffset(0xB0)] public hkaSkeleton* Skeleton;
}

[StructLayout(LayoutKind.Explicit, Size = 0x58)]
internal unsafe struct HkaQuantizedCompressedAnimation
{
    [FieldOffset(0x00)] public hkaAnimation Animation;
    [FieldOffset(0x38)] public hkArray<byte> Data;
    [FieldOffset(0x50)] public hkaSkeleton* Skeleton;
}
