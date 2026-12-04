using System.Globalization;
using UnityEngine;
using UnityEngine.UI;

/// <summary>Scene controls for the shared Outer-region tuning in both audio previews.</summary>
public sealed class InstrumentRegionPreviewControls : MonoBehaviour
{
    [SerializeField] private InstrumentSamplePlayer player;
    [SerializeField] private Slider outerVolumeSlider;
    [SerializeField] private InputField outerVolumeField;
    [SerializeField] private Slider[] outerPitchSliders;
    [SerializeField] private InputField[] outerPitchFields;

    private void Start()
    {
        Bind(outerVolumeSlider, outerVolumeField, -1);
        for (int index = 0; index < outerPitchSliders.Length; index++)
            Bind(outerPitchSliders[index], outerPitchFields[index], index * InstrumentSoundProfile.StrengthCount);
    }

    private void Bind(Slider slider, InputField field, int sample)
    {
        slider.onValueChanged.AddListener(value =>
        {
            Set(sample, Mathf.Round(value * 100f) / 100f);
            Refresh(slider, field, sample);
        });
        field.onEndEdit.AddListener(text =>
        {
            if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
                && float.IsFinite(value)) Set(sample, value);
            Refresh(slider, field, sample);
        });
        Refresh(slider, field, sample);
    }

    private void Set(int sample, float value)
    {
        if (sample < 0) player.SetOuterVolume(value);
        else player.SetOuterPitchMultiplier(sample, value);
    }

    private void Refresh(Slider slider, InputField field, int sample)
    {
        float value = sample < 0 ? player.Profile.OuterVolume : player.Profile.GetOuterPitchMultiplier(sample);
        slider.SetValueWithoutNotify(value);
        field.SetTextWithoutNotify(value.ToString("0.00", CultureInfo.InvariantCulture));
    }

    public void RefreshFromInspector(InstrumentSamplePlayer changedPlayer)
    {
        if (player != changedPlayer) return;
        Refresh(outerVolumeSlider, outerVolumeField, -1);
        for (int index = 0; index < outerPitchSliders.Length; index++)
            Refresh(outerPitchSliders[index], outerPitchFields[index], index * InstrumentSoundProfile.StrengthCount);
    }
}
