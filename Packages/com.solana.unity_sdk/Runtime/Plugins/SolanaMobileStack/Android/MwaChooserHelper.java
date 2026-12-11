package com.solana.unity.mwa;

import android.app.Activity;
import android.content.ActivityNotFoundException;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.content.pm.ResolveInfo;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.drawable.Drawable;
import android.net.Uri;
import android.util.Base64;
import java.io.ByteArrayOutputStream;
import java.util.HashSet;
import java.util.List;
import java.util.Set;

/** Wallet discovery + targeted launches for the Mobile Wallet Adapter. No manifest entry. */
public final class MwaChooserHelper {

    // Same URI shape the association intent uses, so a wallet that answers the probe is a
    // wallet that will answer the real intent. Values are placeholders; nothing is launched.
    // Package-visible: WalletPickActivity filters the system picker by the SAME probe.
    static final String WALLET_PROBE_URI = "solana-wallet:/v1/associate/local?association=probe&port=0";

    // queryWalletPackages() line format, split by the C# side (MwaInstalledWallets.ParseWalletList).
    private static final char FIELD_SEPARATOR = '|';
    private static final char RECORD_SEPARATOR = '\n';

    // Icon raster size, in pixels. Bounds an app-declared intrinsic size we do not control;
    // the sheet draws the icon at ~160 UI units, so 192 is already generous.
    private static final int ICON_FALLBACK_PIXELS = 144;
    private static final int ICON_MIN_PIXELS = 48;
    private static final int ICON_MAX_PIXELS = 192;

    private MwaChooserHelper() {}

    // Which wallets are INSTALLED — asked without opening anything, which is the whole point:
    // the OS chooser answers the same question only by launching the wallet at the same time.
    // Returns "package|label" lines, and "" (never a throw) when the query cannot run.
    // NOTE: needs the <queries><intent> element in AndroidManifest.xml, or API 30+ filters
    // every wallet but app.phantom out of the result.
    public static String queryWalletPackages(Activity activity) {
        if (activity == null) {
            return "";
        }
        try {
            PackageManager packageManager = activity.getPackageManager();
            // No category on the probe on purpose: filter matching requires the INTENT's
            // categories to be a subset of the filter's, so a bare probe matches the widest set.
            Intent probe = new Intent(Intent.ACTION_VIEW, Uri.parse(WALLET_PROBE_URI));
            List<ResolveInfo> matches = packageManager.queryIntentActivities(probe, 0);
            if (matches == null) {
                return "";
            }

            StringBuilder result = new StringBuilder();
            Set<String> seen = new HashSet<String>();
            for (ResolveInfo match : matches) {
                if (match == null || match.activityInfo == null) {
                    continue;
                }
                String pkg = match.activityInfo.packageName;
                if (pkg == null || pkg.length() == 0 || !seen.add(pkg)) {
                    continue;
                }
                result.append(pkg)
                      .append(FIELD_SEPARATOR)
                      .append(readLabel(match, packageManager, pkg))
                      .append(RECORD_SEPARATOR);
            }
            return result.toString();
        } catch (Exception e) {
            return "";
        }
    }

    // The package name is the fallback, not "Unknown": it is at least true, and the C# side
    // needs SOMETHING to draw a row with. Separators are stripped so one bad label cannot
    // shift every field after it.
    private static String readLabel(ResolveInfo match, PackageManager packageManager, String pkg) {
        String label = null;
        try {
            CharSequence loaded = match.loadLabel(packageManager);
            label = loaded == null ? null : loaded.toString().trim();
        } catch (Exception e) {
            label = null;
        }
        if (label == null || label.length() == 0) {
            label = pkg;
        }
        return label.replace(FIELD_SEPARATOR, ' ').replace(RECORD_SEPARATOR, ' ').replace('\r', ' ');
    }

    // The app's OWN launcher icon as Base64 PNG: the sheet row is a logo, and only PackageManager
    // knows what it is. Base64, not byte[] — one JNI string has no array-marshalling surprises.
    // Returns "" (never a throw) for a package that is gone or has no drawable icon.
    public static String queryWalletIcon(Activity activity, String pkg) {
        if (activity == null || pkg == null || pkg.length() == 0) {
            return "";
        }
        Bitmap bitmap = null;
        try {
            PackageManager packageManager = activity.getPackageManager();
            Drawable icon = packageManager.getApplicationIcon(pkg);
            if (icon == null) {
                return "";
            }
            bitmap = rasterize(icon);
            ByteArrayOutputStream png = new ByteArrayOutputStream();
            if (!bitmap.compress(Bitmap.CompressFormat.PNG, 100, png)) {
                return "";
            }
            return Base64.encodeToString(png.toByteArray(), Base64.NO_WRAP);
        } catch (Exception e) {
            return "";
        } finally {
            if (bitmap != null) {
                bitmap.recycle();
            }
        }
    }

    // Drawn, not cast to BitmapDrawable: an adaptive icon (every modern wallet) is a layered
    // drawable with no bitmap of its own, and casting would drop those apps to a placeholder.
    // Intrinsic size is clamped because a vector drawable can report 0 or something absurd.
    private static Bitmap rasterize(Drawable icon) {
        int intrinsic = Math.max(icon.getIntrinsicWidth(), icon.getIntrinsicHeight());
        int size = intrinsic <= 0 ? ICON_FALLBACK_PIXELS
                : Math.max(ICON_MIN_PIXELS, Math.min(ICON_MAX_PIXELS, intrinsic));
        Bitmap bitmap = Bitmap.createBitmap(size, size, Bitmap.Config.ARGB_8888);
        icon.setBounds(0, 0, size, size);
        icon.draw(new Canvas(bitmap));
        return bitmap;
    }

    // Opens `url` in ONE named package, so a universal link cannot be handed to a browser
    // (which would put a connect URL carrying dapp_encryption_public_key in history/extensions).
    // Returns false — never throws — when that package cannot handle it, so C# can fall back.
    public static boolean launchTargeted(Activity activity, String url, String pkg) {
        if (activity == null || url == null || url.length() == 0 || pkg == null || pkg.length() == 0) {
            return false;
        }
        try {
            // No FLAG_ACTIVITY_NEW_TASK: it put the wallet's Connect screen in a task of its own,
            // behind the empty wallet window the MWA intent had already opened — visible wallet,
            // no prompt to tap. We launch from a real Activity, so the flag is not needed.
            Intent intent = new Intent(Intent.ACTION_VIEW, Uri.parse(url)).setPackage(pkg);
            activity.startActivity(intent);
            return true;
        } catch (ActivityNotFoundException e) {
            return false;
        } catch (Exception e) {
            return false;
        }
    }

}
