using System.Collections.Generic;
using TMPro;
using UnityEngine;

/// <summary>
/// Loss-specific half of the end-of-match recap — adds the GameId text on top of ResultPopup's
/// shared TText2/CText2/KeepText/cards-row/FairBtn/ButtonClose/ButtonBack wiring. WinPopup has
/// the same GameId node in its own prefab and fills it in the same way.
/// </summary>
public class LosePopup : ResultPopup
{
    /// <summary>Overload adding matchNumberId (GameId node's "#????" prefab placeholder — MatchManager's short display number for the match, not GameStateEvent.GameId) on top of ResultPopup.Show's shared cards/totalValue/cardsCount/isPve.</summary>
    public void Show(List<CardTileData> cards, string totalValue, int cardsCount, string matchNumberId, bool isPve = false)
    {
        base.Show(cards, totalValue, cardsCount, isPve);
        if (_gameIdText != null) _gameIdText.text = $"#{matchNumberId}";
    }
}
