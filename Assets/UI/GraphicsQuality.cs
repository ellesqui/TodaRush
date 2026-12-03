using UnityEngine;
using TMPro;

// Graphics Quality for every scene (MainMenu, MainMap, Level_02, Level_03).
// Options: Low, Medium, High. The choice is saved and applied again in every scene.
public class GraphicsQuality : MonoBehaviour
{
    public TMP_Dropdown qualityDropdown;   // drag the QualityDropdown here
    private const string QualityKey = "Settings_Quality";

    void Start()
    {
        if (qualityDropdown != null)
        {
            qualityDropdown.ClearOptions();
            qualityDropdown.AddOptions(new System.Collections.Generic.List<string> { "Low", "Medium", "High" });
            qualityDropdown.onValueChanged.AddListener(SetQuality);
        }

        // Apply the saved quality (Medium = 1 if nothing was saved yet)
        int saved = PlayerPrefs.GetInt(QualityKey, 1);
        saved = Mathf.Clamp(saved, 0, QualitySettings.names.Length - 1);
        QualitySettings.SetQualityLevel(saved, true);

        if (qualityDropdown != null) qualityDropdown.SetValueWithoutNotify(saved);
    }

    // 0 = Low, 1 = Medium, 2 = High
    public void SetQuality(int index)
    {
        QualitySettings.SetQualityLevel(index, true);
        PlayerPrefs.SetInt(QualityKey, index);
        PlayerPrefs.Save();
    }
}
