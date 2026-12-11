package com.solana.unity.mwa;

import android.app.Activity;
import android.content.ComponentName;
import android.content.Intent;
import android.net.Uri;
import android.os.Bundle;

/**
 * Asks WHICH wallet through ACTION_PICK_ACTIVITY — the system's own picker, but it answers with
 * a ComponentName instead of launching, so the wallet is known BEFORE anything opens. Answer is
 * left in a static for JNI, never pushed to Unity. See PATCHES.md, "P13". Not exported.
 */
public final class WalletPickActivity extends Activity {

    /** No answer yet. Also what consumeResult() leaves behind, so one answer is read once. */
    public static final String RESULT_PENDING = "pending";

    /** The user dismissed the picker, or it went away without choosing. Open nothing. */
    public static final String RESULT_CANCELLED = "cancelled";

    /** This device has no ACTION_PICK_ACTIVITY. The caller must fall back, not wait. */
    public static final String RESULT_UNAVAILABLE = "unavailable";

    /** Prefix for a real answer: RESULT_PICKED_PREFIX + package name. */
    public static final String RESULT_PICKED_PREFIX = "picked:";

    private static final int REQUEST_PICK = 0x5713;
    private static final String STATE_LAUNCHED = "launched";
    private static final String STATE_WENT_AWAY = "wentAway";

    // Written on the Android main thread, read from Unity's thread over JNI — hence volatile.
    private static volatile String sResult = RESULT_PENDING;

    private boolean mLaunched;
    private boolean mWentAway;
    private boolean mAnswered;

    /**
     * Shows the picker. Returns false only when this activity itself could not be started (a
     * missing manifest entry), which no amount of waiting would fix.
     */
    public static boolean start(Activity activity) {
        if (activity == null) {
            sResult = RESULT_UNAVAILABLE;
            return false;
        }
        sResult = RESULT_PENDING;
        try {
            activity.startActivity(new Intent(activity, WalletPickActivity.class));
            return true;
        } catch (Exception e) {
            sResult = RESULT_UNAVAILABLE;
            return false;
        }
    }

    /** The recorded answer, cleared as it is read so a stale one cannot answer the next pick. */
    public static String consumeResult() {
        String current = sResult;
        sResult = RESULT_PENDING;
        return current;
    }

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        if (savedInstanceState != null) {
            mLaunched = savedInstanceState.getBoolean(STATE_LAUNCHED);
            mWentAway = savedInstanceState.getBoolean(STATE_WENT_AWAY);
        }
        if (mLaunched) {
            return;
        }
        mLaunched = true;
        try {
            startActivityForResult(buildPickIntent(), REQUEST_PICK);
        } catch (Exception e) {
            // No system picker on this build of Android. Answer straight away rather than
            // stranding the login: the caller's fallback needs to hear about it.
            record(RESULT_UNAVAILABLE);
            finish();
        }
    }

    // EXTRA_INTENT is what filters the list down to the wallets — same probe URI the
    // PackageManager scan uses, so the picker can never offer a wallet the scan did not see.
    private static Intent buildPickIntent() {
        Intent inner = new Intent(Intent.ACTION_VIEW, Uri.parse(MwaChooserHelper.WALLET_PROBE_URI));
        Intent pick = new Intent(Intent.ACTION_PICK_ACTIVITY);
        pick.putExtra(Intent.EXTRA_INTENT, inner);
        pick.putExtra(Intent.EXTRA_TITLE, "Choose a wallet");
        return pick;
    }

    @Override
    protected void onSaveInstanceState(Bundle outState) {
        super.onSaveInstanceState(outState);
        outState.putBoolean(STATE_LAUNCHED, mLaunched);
        outState.putBoolean(STATE_WENT_AWAY, mWentAway);
    }

    @Override
    protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        super.onActivityResult(requestCode, resultCode, data);
        if (requestCode != REQUEST_PICK) {
            return;
        }
        ComponentName chosen = resultCode == RESULT_OK && data != null ? data.getComponent() : null;
        String pkg = chosen == null ? null : chosen.getPackageName();
        record(pkg == null || pkg.length() == 0 ? RESULT_CANCELLED : RESULT_PICKED_PREFIX + pkg);
        finish();
    }

    @Override
    protected void onPause() {
        super.onPause();
        mWentAway = true;
    }

    @Override
    protected void onResume() {
        super.onResume();
        if (mAnswered) {
            finish();
            return;
        }
        // Back in front with nothing recorded means the picker vanished without answering. Treat
        // it as a cancel: this activity draws nothing, so staying would look like a frozen app.
        if (mWentAway) {
            record(RESULT_CANCELLED);
            finish();
        }
    }

    @Override
    protected void onDestroy() {
        super.onDestroy();
        // Last resort. Every way out of here has to leave an answer, or the login waits forever.
        if (!mAnswered) {
            record(RESULT_CANCELLED);
        }
    }

    private void record(String result) {
        mAnswered = true;
        sResult = result;
    }
}
