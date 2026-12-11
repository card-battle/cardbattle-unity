using System;
using System.Collections.Generic;
using System.Text;
using Cysharp.Threading.Tasks;
using Newtonsoft.Json;
using UnityEngine.Networking;

/// <summary>
/// Thrown by RestHelper.PostJson/GetJson on any non-success UnityWebRequest result.
/// Carries the raw HTTP status in <see cref="ResponseCode"/> (and body) so callers
/// can branch on it — e.g. treat 401 as "re-authenticate" rather than a transient
/// retry. Message format is kept identical to the old plain-Exception text so
/// existing log output is unchanged; anything catching Exception still catches this.
/// </summary>
public class ApiException : Exception
{
    public long ResponseCode { get; }
    public string ResponseBody { get; }

    /// <summary>True for HTTP 401 — the access token is missing/expired/invalid, so retrying the same request as-is won't help.</summary>
    public bool IsUnauthorized => ResponseCode == 401;

    public ApiException(string method, string url, long responseCode, string error, string body)
        : base($"{method} {url} failed ({responseCode}): {error} — {body}")
    {
        ResponseCode = responseCode;
        ResponseBody = body;
    }
}

public static class RestHelper
{
    // UnityWebRequest.timeout defaults to 0 (no timeout at all — it'll wait as long as the
    // OS/network stack itself does, which can be minutes) if never set. Every call here goes
    // through this same bound so a dead/unreachable server can't hang a caller indefinitely.
    private const int TimeoutSeconds = 15;

    /// <summary>Newtonsoft-serializes body, POSTs it (with optional headers, e.g. Authorization), awaits the UnityWebRequest without blocking the main thread, and deserializes the response as T. Throws ApiException on a non-success result (including a timeout after TimeoutSeconds).</summary>
    public static async UniTask<T> PostJson<T>(string url, object body, IDictionary<string, string> headers = null)
    {
        string json = JsonConvert.SerializeObject(body);

        using var request = new UnityWebRequest(url, "POST");
        request.timeout = TimeoutSeconds;
        request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json));
        request.downloadHandler = new DownloadHandlerBuffer();
        request.SetRequestHeader("Content-Type", "application/json");
        if (headers != null)
        {
            foreach (var header in headers)
                request.SetRequestHeader(header.Key, header.Value);
        }

        var op = request.SendWebRequest();
        while (!op.isDone) await UniTask.Yield();

        if (request.result != UnityWebRequest.Result.Success)
        {
            throw new ApiException("POST", url, request.responseCode, request.error, request.downloadHandler.text);
        }

        return JsonConvert.DeserializeObject<T>(request.downloadHandler.text);
    }

    /// <summary>GETs the URL with optional headers (e.g. Authorization), awaits the UnityWebRequest without blocking the main thread, and deserializes the response as T. Throws ApiException on a non-success result (including a timeout after TimeoutSeconds).</summary>
    public static async UniTask<T> GetJson<T>(string url, IDictionary<string, string> headers = null)
    {
        using var request = UnityWebRequest.Get(url);
        request.timeout = TimeoutSeconds;
        if (headers != null)
        {
            foreach (var header in headers)
                request.SetRequestHeader(header.Key, header.Value);
        }

        var op = request.SendWebRequest();
        while (!op.isDone) await UniTask.Yield();

        if (request.result != UnityWebRequest.Result.Success)
        {
            throw new ApiException("GET", url, request.responseCode, request.error, request.downloadHandler.text);
        }

        return JsonConvert.DeserializeObject<T>(request.downloadHandler.text);
    }

    /// <summary>PATCHes multipart/form-data (partial update — only include the form sections
    /// the caller actually wants to change, e.g. just "username" with no "avatar" section) with
    /// optional headers (e.g. Authorization), awaits the UnityWebRequest without blocking the
    /// main thread, and deserializes the response as T. Built via UnityWebRequest.Post (the only
    /// built-in ctor that assembles the multipart body/boundary/Content-Type for us), then the
    /// method string is overridden to PATCH — UnityWebRequest has no multipart PATCH ctor of its
    /// own. Throws ApiException on a non-success result (including a timeout after TimeoutSeconds).</summary>
    public static async UniTask<T> PatchMultipart<T>(string url, List<IMultipartFormSection> formSections,
        IDictionary<string, string> headers = null)
    {
        using var request = UnityWebRequest.Post(url, formSections);
        request.method = "PATCH";
        request.timeout = TimeoutSeconds;
        if (headers != null)
        {
            foreach (var header in headers)
                request.SetRequestHeader(header.Key, header.Value);
        }

        var op = request.SendWebRequest();
        while (!op.isDone) await UniTask.Yield();

        if (request.result != UnityWebRequest.Result.Success)
        {
            throw new ApiException("PATCH", url, request.responseCode, request.error, request.downloadHandler.text);
        }

        return JsonConvert.DeserializeObject<T>(request.downloadHandler.text);
    }
}
