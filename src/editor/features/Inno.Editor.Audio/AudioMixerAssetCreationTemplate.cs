using Inno.Audio;
using Inno.Editor.Assets;

namespace Inno.Editor.Audio;

[AssetCreationMenu("inno.asset-create.audio-mixer", "Audio Mixer", ".iasset", "New Audio Mixer", groupOrder: 300)]
internal sealed class AudioMixerAssetCreationTemplate : AssetCreationTemplate<AudioMixerAsset>;
