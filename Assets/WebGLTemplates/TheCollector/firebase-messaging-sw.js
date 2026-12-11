// Firebase Cloud Messaging background-notification worker. Must be served at exactly
// "/firebase-messaging-sw.js" from the site root (Firebase's client SDK hardcodes that path when
// registering it) — this file lives next to index.html so Unity's WebGL build copies it there
// automatically. Only needed for pushes that arrive while the tab isn't focused/open; foreground
// pushes are handled entirely in index.html's onMessage bridge instead (see
// window.__firebaseMessagingOnMessage), which never touches this file.
//
// Service workers can't use the ES-module firebase-js-sdk import syntax index.html uses, so this
// uses the compat build (importScripts) instead — that's a Firebase-imposed constraint, not a
// choice made here. Keep the version pinned here in sync with index.html's.
importScripts("https://www.gstatic.com/firebasejs/12.18.0/firebase-app-compat.js");
importScripts("https://www.gstatic.com/firebasejs/12.18.0/firebase-messaging-compat.js");

// Same config as index.html's firebaseConfig (this file can't import from that page, so the
// object is duplicated here — keep both in sync by hand). measurementId isn't needed here since
// this worker never touches Analytics.
firebase.initializeApp({
  apiKey: "REPLACE_ME",
  authDomain: "REPLACE_ME",
  projectId: "REPLACE_ME",
  storageBucket: "REPLACE_ME",
  messagingSenderId: "REPLACE_ME",
  appId: "REPLACE_ME",
});

firebase.messaging();
