using UnityEngine;

// ReSharper disable once CheckNamespace

public static class LocalAssociationIntentCreator
{
    /// <summary>The association URL, split out so the [WalletOpen] log reports the URL that is
    /// actually launched rather than a second copy of the format that could drift from it.</summary>
    public static string AssociationUrl(string associationToken, int port) =>
        $"{AssociationContract.SchemeMobileWalletAdapter}:/" +
        $"{AssociationContract.LocalPathSuffix}?association={associationToken}&port={port}";

    public static AndroidJavaObject CreateAssociationIntent(
        string associationToken, int port, string targetPackage = null)
    {
        var intent = new AndroidJavaObject("android.content.Intent");
        intent.Call<AndroidJavaObject>("setAction", "android.intent.action.VIEW");
        intent.Call<AndroidJavaObject>("addCategory", "android.intent.category.BROWSABLE");
        var uriClass = new AndroidJavaClass("android.net.Uri");
        var uriData = uriClass.CallStatic<AndroidJavaObject>("parse",
            AssociationUrl(associationToken, port));
        intent.Call<AndroidJavaObject>("setData", uriData);

        if (!string.IsNullOrEmpty(targetPackage))
        {
            intent.Call<AndroidJavaObject>("setPackage", targetPackage);
        }

        return intent;
    }
}
