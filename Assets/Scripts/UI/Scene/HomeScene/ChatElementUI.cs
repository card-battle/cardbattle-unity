using TMPro;
using UnityEngine;

/// <summary>
/// One row of ChatPopup's message list (ChatElement.prefab: AvatarRect + NameText + Bubble >
/// BodyText). Goes through _bubbleText (ChatBubbleText, on Bubble) rather than writing BodyText
/// directly, since that's what applies the _maxWidth wrap cap; its Awake() hides Bubble until
/// the first SetText, so this row's Bubble is invisible for one frame after Instantiate until
/// SetData runs.
///
/// Height (225 min, grows for tall names/messages) is handled by the prefab, not this script:
/// root has a LayoutElement (minHeight 225) alongside its VerticalLayoutGroup, plus a
/// ContentSizeFitter (Vertical = Preferred Size) that sizes it off the max of that minHeight
/// and the VerticalLayoutGroup's computed preferred height. Reading sizeDelta here right after
/// SetText would race the layout rebuild anyway — TMP/ContentSizeFitter apply on the next
/// LayoutRebuilder pass, not synchronously inside SetText.
/// </summary>
public class ChatElementUI : MonoBehaviour
{
    [SerializeField] private AvatarRect _avatarRect;
    [SerializeField] private TextMeshProUGUI _nameText;
    [SerializeField] private ChatBubbleText _bubbleText;

    private ChatMessage _data;

    /// <summary>The ChatMessage this row is currently showing.</summary>
    public ChatMessage Data => _data;

    public void SetData(ChatMessage message)
    {
        _data = message;
        if (message == null) return;

        // Player-supplied — escaped so rich-text tags in a name/message render as typed instead of
        // styling the row (see StringFormat.EscapeRichText).
        if (_nameText != null) _nameText.text = StringFormat.EscapeRichText(message.DisplayName);
        if (_bubbleText != null) _bubbleText.SetText(StringFormat.EscapeRichText(message.Content));
        if (_avatarRect != null) _avatarRect.SetAvatar(message.Avatar);
    }
}