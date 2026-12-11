using UnityEngine;

/// <summary>
/// Small standalone tunables that don't belong to any single feature's own config
/// (unlike ServerConfig's per-environment URLs/keys, these are the same value everywhere) —
/// shared by whichever scene components need them: ChatPopup's keyboard-avoid smoothing,
/// GameManager's wallet-cache-time threshold.
///
/// Create an instance via Assets > Create > The Collector > Game Config.
/// </summary>
[CreateAssetMenu(fileName = "GameConfig", menuName = "The Collector/Game Config")]
public class GameConfig : ScriptableObject
{
    [Tooltip("Speed of ChatPopup's sheet slide when the keyboard opens/closes, in canvas units/sec.")]
    [SerializeField]
    private float _keyboardAvoidSmoothTime = 0.15f;

    [Tooltip(
        "Threshold (seconds) for CardDataCache's app-resume wallet-asset refetch — only refetches " +
        "if the app was backgrounded at least this long.")]
    [SerializeField]
    private float _walletCacheTimeSeconds = 5 * 60f;

    [Tooltip("SOL amount reserved for network fees on a transfer, in SOL (not lamports).")]
    [SerializeField]
    private double _solTransfer = 0.0002;

    public float KeyboardAvoidSmoothTime => _keyboardAvoidSmoothTime;
    public float WalletCacheTimeSeconds => _walletCacheTimeSeconds;
    public double SolTransfer => _solTransfer;
}
