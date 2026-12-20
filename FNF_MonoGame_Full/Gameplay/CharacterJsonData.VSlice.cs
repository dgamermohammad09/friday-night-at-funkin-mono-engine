using Newtonsoft.Json;

namespace FNF_MonoGame.Gameplay;

/// <summary>V-Slice character JSON "healthIcon" block (funkin.data.character.CharacterData.HealthIconData).</summary>
public class VSliceHealthIconData
{
    [JsonProperty("id")] public string Id { get; set; }
    [JsonProperty("scale")] public float? Scale { get; set; }
    [JsonProperty("flipX")] public bool FlipX { get; set; }
    [JsonProperty("isPixel")] public bool IsPixel { get; set; }
    [JsonProperty("offsets")] public float[] Offsets { get; set; }
}

public partial class CharacterJsonData
{
    [JsonProperty("healthIcon")] public VSliceHealthIconData VSliceHealthIcon { get; set; }
    /// <summary>CharacterData.atlasSettings (TextureAtlasData); null -> DEFAULT_ATLASSETTINGS (swfMode true).</summary>
    [JsonProperty("atlasSettings")] public Newtonsoft.Json.Linq.JObject AtlasSettings { get; set; }

    /// <summary>flixel-animate swfMode of this character's atlas: DEFAULT_ATLASSETTINGS.swfMode = true when the JSON has
    /// no atlasSettings; a given atlasSettings without swfMode resolves to false (Paths.getAnimateAtlas: swfMode ?? false).</summary>
    [JsonIgnore] public bool AtlasSwfMode => AtlasSettings == null || ((AtlasSettings["swfMode"]?.Type == Newtonsoft.Json.Linq.JTokenType.Boolean) && (bool)AtlasSettings["swfMode"]);
}
