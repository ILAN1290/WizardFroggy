using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

public class OpenControls : MonoBehaviour
{
    [SerializeField] private GameObject options;
    [SerializeField] private GameObject keyboardControls;
    [SerializeField] private GameObject gamepadControls;

    [SerializeField] private Image leaflet;
    [SerializeField] private Sprite controlsLeafletSprite;
    private GameObject updatedKeyboardControls;

    public void OpenKeyboardControls()
    {
        options.SetActive(false);
        leaflet.sprite = controlsLeafletSprite;
        keyboardControls.SetActive(true);
        ShowUpdatedKeyboardControls();
    }
    public void OpenGamepadControls()
    {
        options.SetActive(false);
        leaflet.sprite = controlsLeafletSprite;
        gamepadControls.SetActive(true);
    }

        

    private void ShowUpdatedKeyboardControls()
    {
        if (keyboardControls == null)
            return;

        if (updatedKeyboardControls == null)
        {
            Transform existing = keyboardControls.transform.Find("Updated Keyboard Controls");
            if (existing != null)
                updatedKeyboardControls = existing.gameObject;
            else
            {
                updatedKeyboardControls = new GameObject(
                    "Updated Keyboard Controls",
                    typeof(RectTransform), typeof(Image));
                updatedKeyboardControls.transform.SetParent(keyboardControls.transform, false);
            }
        }

        RectTransform panel = updatedKeyboardControls.GetComponent<RectTransform>();
        panel.anchorMin = new Vector2(0.06f, 0.04f);
        panel.anchorMax = new Vector2(0.94f, 0.48f);
        panel.offsetMin = Vector2.zero;
        panel.offsetMax = Vector2.zero;

        Image background = updatedKeyboardControls.GetComponent<Image>();
        background.color = new Color(0.12f, 0.085f, 0.055f, 0.94f);
        background.raycastTarget = false;

        TextMeshProUGUI label = updatedKeyboardControls.GetComponentInChildren<TextMeshProUGUI>();
        if (label == null)
        {
            GameObject textObject = new GameObject(
                "Controls Text", typeof(RectTransform), typeof(TextMeshProUGUI));
            textObject.transform.SetParent(updatedKeyboardControls.transform, false);
            label = textObject.GetComponent<TextMeshProUGUI>();
        }

        RectTransform textRect = label.GetComponent<RectTransform>();
        textRect.anchorMin = new Vector2(0.035f, 0.04f);
        textRect.anchorMax = new Vector2(0.965f, 0.96f);
        textRect.offsetMin = Vector2.zero;
        textRect.offsetMax = Vector2.zero;

        label.text = "WASD — движение\nЛКМ — атака в сторону курсора\nПКМ — парирование\nE — щит / взаимодействие\nУдерживайте Q — выбор заклинания, отпустите Q — подтвердить\nESC — меню паузы";
        label.alignment = TextAlignmentOptions.Center;
        label.fontSize = 25f;
        label.color = new Color(0.97f, 0.91f, 0.78f, 1f);
        label.textWrappingMode = TextWrappingModes.Normal;
        label.raycastTarget = false;
    }

}
