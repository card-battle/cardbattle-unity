mergeInto(LibraryManager.library, {
  // LOCAL PATCH (see PATCHES.md, "Backpack answers a sign aimed at Phantom"). allowXnftDetect
  // gates the window.xnft probe below. Reading window.xnft.solana.publicKey is NOT free: that
  // object is Backpack's provider, and touching it while Backpack is locked makes the extension
  // raise its own unlock window in the middle of our connect/sign. Patch 111 only threw the
  // RESULT away on the C# side, so the probe still ran and still woke Backpack. A game that is
  // never an xNFT container passes 0 and this never reads window.xnft at all.
  InitWalletAdapter: async function (callback, rpcClusterPtr, allowXnftDetect) {
    const isXnft = allowXnftDetect
      ? Boolean(
          "xnft" in window &&
            window.xnft != undefined &&
            window.xnft.solana != undefined &&
            window.xnft.solana.publicKey != undefined
        )
      : false;
    if (!allowXnftDetect) {
      console.log(
        "[WebGL] XNFT auto-detect is off — window.xnft is left untouched and the wallet list is used."
      );
    }
    window.rpcCluster = UTF8ToString(rpcClusterPtr);
    // Add UnityWalletAdapter from CDN
    if (window.walletAdapterLib == undefined) {
      var script = document.createElement("script");
      script.src =
        "https://cdn.jsdelivr.net/npm/@magicblock-labs/unity-wallet-adapter@1.2.1";
      document.head.appendChild(script);
      script.onload = function () {
        {{{ makeDynCall('vi', 'callback') }}}(isXnft);
      };
    } else {
      window.walletAdapterLib.refreshWalletAdapters();
      {{{ makeDynCall('vi', 'callback') }}}(isXnft);
    }
  },
  ExternGetWallets: async function (callback) {
    try {
      const wallets = await window.walletAdapterLib.getWallets();
      var bufferSize = lengthBytesUTF8(wallets) + 1;
      var walletsPtr = _malloc(bufferSize);
      stringToUTF8(wallets, walletsPtr, bufferSize);
      {{{ makeDynCall('vi', 'callback') }}}(walletsPtr);
    } catch (err) {
      console.error(err.message);
      {{{ makeDynCall('vi', 'callback') }}}(null);
    }
  },
  ExternConnectWallet: async function (walletNamePtr, callback) {
    try {
      const walletName = UTF8ToString(walletNamePtr);
      var pubKey;
      if (walletName === "XNFT") {
        pubKey = window.xnft.solana.publicKey.toString();
      } else {
        pubKey = await window.walletAdapterLib.connectWallet(walletName);
      }
      if (pubKey == undefined) {
        throw new Error("Unable to connect to: " + walletName);
      }
      var bufferSize = lengthBytesUTF8(pubKey) + 1;
      var pubKeyPtr = _malloc(bufferSize);
      stringToUTF8(pubKey, pubKeyPtr, bufferSize);
      {{{ makeDynCall('vi', 'callback') }}}(pubKeyPtr);
    } catch (err) {
      console.error(err.message);
      {{{ makeDynCall('vi', 'callback') }}}(null);
    }
  },
  // LOCAL PATCH (see PATCHES.md, "the browser never heard about the logout"). Upstream ships
  // NO disconnect bridge at all, so a C#-side Logout() left the page's wallet connection fully
  // alive — most visibly for Backpack, whose still-populated window.xnft.solana.publicKey then
  // makes InitWalletAdapter report "xNFT" and skip the wallet-select screen entirely.
  // Fire-and-forget by construction: WalletBase.Logout() is synchronous, so there is no
  // callback to answer and nothing downstream waits on the result.
  ExternDisconnectWallet: async function (walletNamePtr) {
    try {
      const walletName = UTF8ToString(walletNamePtr) || "";
      const lower = walletName.toLowerCase();
      const providers = [];
      const add = function (p) {
        if (p && typeof p.disconnect === "function" && providers.indexOf(p) === -1) {
          providers.push(p);
        }
      };

      // window.walletAdapterLib exposes no adapter handles (its exports are
      // refreshWalletAdapters/connectWallet/sign*/getWallets only), so the injected providers
      // are the only thing reachable from here. Named wallet first: disconnect exactly the one
      // the user is leaving.
      if (walletName === "XNFT" || lower.indexOf("backpack") !== -1) {
        add(window.backpack);
        add(window.xnft && window.xnft.solana);
      }
      if (lower.indexOf("phantom") !== -1) {
        add(window.phantom && window.phantom.solana);
        add(window.solana);
      }
      if (lower.indexOf("solflare") !== -1) {
        add(window.solflare);
      }

      // Unmapped wallet (any wallet-standard extension we do not name above): sweep the known
      // globals. Providers are per-page, so disconnecting one the user was not leaving costs
      // nothing beyond a reconnect on this page.
      if (providers.length === 0) {
        add(window.solana);
        add(window.backpack);
        add(window.solflare);
        add(window.phantom && window.phantom.solana);
        add(window.xnft && window.xnft.solana);
      }

      if (providers.length === 0) {
        console.warn(
          "Disconnect: no injected provider exposed disconnect() for " + walletName
        );
      }

      for (var i = 0; i < providers.length; i++) {
        try {
          await providers[i].disconnect();
        } catch (err) {
          // A provider that refuses (or has already dropped the session) must not stop the
          // others: this is best-effort cleanup, not a transaction.
          console.warn(
            "Disconnect failed for " +
              walletName +
              ": " +
              (err && err.message ? err.message : err)
          );
        }
      }

      // Re-read the adapter list so the next getWallets() reflects the now-disconnected state.
      if (
        window.walletAdapterLib &&
        typeof window.walletAdapterLib.refreshWalletAdapters === "function"
      ) {
        window.walletAdapterLib.refreshWalletAdapters();
      }
    } catch (err) {
      console.error(err && err.message ? err.message : err);
    }
  },
  ExternSignTransactionWallet: async function (
    walletNamePtr,
    transactionPtr,
    callback
  ) {
    try {
      const walletName = UTF8ToString(walletNamePtr);
      var base64transaction = UTF8ToString(transactionPtr);
      let signedTransaction;
      if (walletName === "XNFT") {
        const transaction =
          window.walletAdapterLib.getTransactionFromStr(base64transaction);
        signedTransaction = await window.xnft.solana.signTransaction(
          transaction
        );
      } else {
        signedTransaction = await window.walletAdapterLib.signTransaction(
          walletName,
          base64transaction
        );
      }
      let txStr = Buffer.from(signedTransaction.serialize()).toString("base64");
      var bufferSize = lengthBytesUTF8(txStr) + 1;
      var txPtr = _malloc(bufferSize);
      stringToUTF8(txStr, txPtr, bufferSize);
      {{{ makeDynCall('vi', 'callback') }}}(txPtr);
    } catch (err) {
      console.error(err.message);
      {{{ makeDynCall('vi', 'callback') }}}(null);
    }
  },
  ExternSignMessageWallet: async function (
    walletNamePtr,
    messagePtr,
    callback
  ) {
    try {
      const walletName = UTF8ToString(walletNamePtr);
      var base64Message = UTF8ToString(messagePtr);
      let signatureStr;
      if (walletName === "XNFT") {
        const messageBytes = Uint8Array.from(atob(base64Message), (c) =>
          c.charCodeAt(0)
        );
        var signedMessage = await window.xnft.solana.signMessage(
          messageBytes
        );
        if (typeof signedMessage === 'object' && signedMessage !== null && 'signature' in signedMessage) {
            signedMessage = signedMessage.signature;
        }
        signatureStr = btoa(String.fromCharCode(...signedMessage));
      } else {
        // LOCAL PATCH (see PATCHES.md #116). Upstream passed `atob(base64Message)` straight in.
        // atob yields a "binary string" (one char per BYTE), but the CDN lib then runs
        // `new TextEncoder().encode(...)` on it, which reads that string as TEXT and re-encodes
        // it as UTF-8 — so every byte >= 0x80 becomes TWO bytes and the wallet signs something
        // other than what C# built. It is lossless only for pure ASCII, which is the only reason
        // the SIWS message has survived it. Decoding the bytes as UTF-8 first makes the round trip
        // exact for any message, since the C# side emits UTF-8 (Encoding.UTF8.GetBytes).
        // Without this, one non-ASCII character in the SIWS statement (a localized string, a
        // curly apostrophe typed into the Inspector field) would make WebGL sign different bytes
        // than it sends to /auth/verify as SignedMessage — an unexplainable verify failure, which
        // WalletConnect's SignatureBelongsTo guard would then report as "another wallet extension
        // signed this", naming the wrong cause entirely.
        var messageBytes = Uint8Array.from(atob(base64Message), function (c) {
          return c.charCodeAt(0);
        });
        // LOCAL PATCH (see PATCHES.md #117). `new TextDecoder()` above defaults to fatal:false —
        // an invalid UTF-8 byte sequence is silently replaced with U+FFFD instead of raising an
        // error, so a corrupted/mis-encoded messageBytes would still decode into *something* and
        // get signed, over bytes that no longer match what /auth/verify expects. Same failure
        // shape #116 exists to prevent (an unexplainable verify failure that SignatureBelongsTo
        // then blames on "another wallet extension" — the wrong cause), just from a different
        // source. fatal:true makes a mis-encoded message fail loudly right here, with a message
        // naming what happened, instead of silently signing corrupted bytes.
        let decodedMessage;
        try {
          decodedMessage = new TextDecoder("utf-8", { fatal: true }).decode(messageBytes);
        } catch (decodeErr) {
          throw new Error(
            "SIWS message bytes are not valid UTF-8 (" + decodeErr.message + ") — refusing to " +
            "sign a corrupted/mis-encoded message."
          );
        }
        var signature = await window.walletAdapterLib.signMessage(
          walletName,
          decodedMessage
        );
        // LOCAL PATCH (see PATCHES.md #115). walletAdapterLib.signMessage (@magicblock-labs/
        // unity-wallet-adapter@1.2.1) swallows EVERY signMessage failure internally (it only
        // console.logs the real error, never rethrows/rejects) and resolves with `undefined`
        // instead — seen both for a genuine wallet-side glitch (Phantom's MV3 service worker
        // dying mid-request -> -32000 "invalid formatting") and for an ordinary user rejection.
        // Without this guard the blind `.toString()` below throws its own unrelated TypeError
        // ("Cannot read properties of undefined"), which reaches the console instead of a
        // message naming what actually happened, and hides whatever the wallet itself logged.
        if (signature == undefined) {
          throw new Error(
            "Wallet did not return a signature (see the wallet/extension error logged above, if any)."
          );
        }
        if(signature instanceof Uint8Array) {
          signatureStr = btoa(String.fromCharCode(...signature));
        } else {
          signatureStr = signature.toString("base64");
        }
      }
      var bufferSize = lengthBytesUTF8(signatureStr) + 1;
      var signaturePtr = _malloc(bufferSize);
      stringToUTF8(signatureStr, signaturePtr, bufferSize);
      {{{ makeDynCall('vi', 'callback') }}}(signaturePtr);
    } catch (err) {
      console.error(err.message);
      {{{ makeDynCall('vi', 'callback') }}}(null);
    }
  },
  ExternSignAllTransactionsWallet: async function (
    walletNamePtr,
    transactionsPtr,
    callback
  ) {
    try {
      const walletName = UTF8ToString(walletNamePtr);
      var base64transactionsStr = UTF8ToString(transactionsPtr);
      var base64transactions = base64transactionsStr.split(",");
      let signedTransactions;
      if (walletName === "XNFT") {
        let transactions = [];
        for (var i = 0; i < base64transactions.length; i++) {
          const transaction = window.walletAdapterLib.getTransactionFromStr(
            base64transactions[i]
          );
          transactions.push(transaction);
        }
        signedTransactions = await window.xnft.solana.signAllTransactions(
          transactions
        );
      } else {
        signedTransactions = await window.walletAdapterLib.signAllTransactions(
          walletName,
          base64transactions
        );
      }
      var serializedSignedTransactions = [];
      for (var i = 0; i < signedTransactions.length; i++) {
        var signedTransaction = signedTransactions[i];
        var txStr = Buffer.from(signedTransaction.serialize()).toString("base64");
        serializedSignedTransactions.push(txStr);
      }
      var txsStr = serializedSignedTransactions.join(",");
      var bufferSize = lengthBytesUTF8(txsStr) + 1;
      var txsPtr = _malloc(bufferSize);
      stringToUTF8(txsStr, txsPtr, bufferSize);
      {{{ makeDynCall('vi', 'callback') }}}(txsPtr);
    } catch (err) {
      console.error(err.message);
      {{{ makeDynCall('vi', 'callback') }}}(null);
    }
  },
  ExternSubscribeWalletEvents: function (walletNamePtr, callback) {
    try {
      const walletName = UTF8ToString(walletNamePtr);
      window.unityWalletEventUnsubs = window.unityWalletEventUnsubs || {};

      if (window.unityWalletEventUnsubs[walletName]) {
        window.unityWalletEventUnsubs[walletName]();
        delete window.unityWalletEventUnsubs[walletName];
      }

      const toPkString = (v) => {
        try {
          if (!v) return null;
          if (typeof v === "string") return v;
          if (Array.isArray(v) && v.length > 0) {
            const first = v[0];
            if (!first) return null;
            return typeof first === "string" ? first : (first.toString ? first.toString() : null);
          }
          return v.toString ? v.toString() : null;
        } catch (_) {
          return null;
        }
      };

      const emit = (evt, data) => {
        const payload = {
          event: evt,
          walletName: walletName,
          publicKey: data && data.publicKey ? toPkString(data.publicKey) : toPkString(data),
          account: data && data.account ? toPkString(data.account) : null,
          accounts: data && data.accounts ? data.accounts.map(toPkString).filter(Boolean) : null,
          error: data && data.message ? String(data.message) : null,
        };
        const json = JSON.stringify(payload);
        const len = lengthBytesUTF8(json) + 1;
        const ptr = _malloc(len);
        stringToUTF8(json, ptr, len);
        {{{ makeDynCall('vi', 'callback') }}}(ptr);
        _free(ptr);
      };

      const tryResolveProvider = () => {
        if (walletName === "XNFT" && window.xnft && window.xnft.solana) {
          return window.xnft.solana;
        }

        if (window.walletAdapterLib) {
          if (typeof window.walletAdapterLib.getWalletAdapter === "function") {
            const a = window.walletAdapterLib.getWalletAdapter(walletName);
            if (a) return a;
          }
          if (typeof window.walletAdapterLib.getWalletByName === "function") {
            const w = window.walletAdapterLib.getWalletByName(walletName);
            if (w && w.adapter) return w.adapter;
            if (w) return w;
          }
          const pools = [window.walletAdapterLib.walletAdapters, window.walletAdapterLib.wallets];
          for (const pool of pools) {
            if (!Array.isArray(pool)) continue;
            for (const item of pool) {
              if (!item) continue;
              if (item.name === walletName) return item.adapter || item;
              if (item.adapter && item.adapter.name === walletName) return item.adapter;
              if (item.wallet && item.wallet.name === walletName) return item.wallet.adapter || item.wallet;
            }
          }
        }

        if (window.solana && walletName.toLowerCase().includes("phantom")) {
          return window.solana;
        }

        return null;
      };

      const provider = tryResolveProvider();
      if (!provider || typeof provider.on !== "function") {
        return;
      }

      const subscriptions = [];
      const on = (evt, fn) => {
        try {
          provider.on(evt, fn);
          subscriptions.push([evt, fn]);
        } catch (_) {}
      };

      on("accountsChanged", (accounts) => emit("accountsChanged", { accounts }));
      on("accountChanged", (account) => emit("accountChanged", { account }));
      on("disconnect", (info) => emit("disconnect", info));
      on("connect", (info) => emit("connect", info));
      on("change", (info) => emit("change", info));

      window.unityWalletEventUnsubs[walletName] = () => {
        if (typeof provider.off === "function") {
          subscriptions.forEach(([evt, fn]) => {
            try {
              provider.off(evt, fn);
            } catch (_) {}
          });
        }
      };
    } catch (err) {
      console.error(err && err.message ? err.message : err);
    }
  },

  ExternUnsubscribeWalletEvents: function (walletNamePtr) {
    try {
      const walletName = UTF8ToString(walletNamePtr);
      if (!window.unityWalletEventUnsubs || !window.unityWalletEventUnsubs[walletName]) {
        return;
      }
      window.unityWalletEventUnsubs[walletName]();
      delete window.unityWalletEventUnsubs[walletName];
    } catch (err) {
      console.error(err && err.message ? err.message : err);
    }
  },
});
