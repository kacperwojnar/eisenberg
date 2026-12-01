"use client";

import { useEffect, useState } from "react";
import { authConfiguration, signInToken, storeSignInToken } from "../../lib/api";

function random(bytes: number) {
  const values = crypto.getRandomValues(new Uint8Array(bytes));
  return btoa(String.fromCharCode(...values)).replaceAll("+", "-").replaceAll("/", "_").replaceAll("=", "");
}

async function challenge(verifier: string) {
  const digest = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(verifier));
  return btoa(String.fromCharCode(...new Uint8Array(digest))).replaceAll("+", "-").replaceAll("/", "_").replaceAll("=", "");
}

/**
 * Sign-in with Microsoft Entra External ID: authorization code with PKCE, straight from the browser.
 * The id token is kept for this browser tab and sent to the API as the bearer token. The extension
 * copies it from this site, so it uses the same account.
 */
export default function LoginPage() {
  const [message, setMessage] = useState("Checking sign-in.");
  const [retry, setRetry] = useState(false);

  useEffect(() => {
    const run = async () => {
      const config = await authConfiguration();
      if (config.mode !== "entra" || !config.tenantId || !config.clientId) {
        window.location.replace("/");
        return;
      }
      if (signInToken()) {
        window.location.replace("/");
        return;
      }
      const query = new URLSearchParams(window.location.search);
      const failure = query.get("error_description") || query.get("error");
      if (failure) {
        setMessage(`Sign-in did not finish: ${failure}`);
        setRetry(true);
        return;
      }
      const code = query.get("code");
      const verifier = sessionStorage.getItem("eisenberg-verifier");
      const state = sessionStorage.getItem("eisenberg-state");
      if (code && verifier) {
        if (state && query.get("state") !== state) {
          setMessage("Sign-in answered for a different attempt. Start again.");
          setRetry(true);
          return;
        }
        setMessage("Finishing sign-in.");
        const body = new URLSearchParams({
          client_id: config.clientId,
          grant_type: "authorization_code",
          code,
          redirect_uri: window.location.origin + "/login",
          code_verifier: verifier
        });
        const token = await fetch(`https://${config.tenantId}.ciamlogin.com/${config.tenantId}/oauth2/v2.0/token`, {
          method: "POST",
          headers: { "Content-Type": "application/x-www-form-urlencoded" },
          body
        });
        const payload = await token.json().catch(() => ({}));
        sessionStorage.removeItem("eisenberg-verifier");
        sessionStorage.removeItem("eisenberg-state");
        if (!token.ok || !payload.id_token) {
          setMessage(`Sign-in did not return a token${payload.error_description ? `: ${payload.error_description}` : "."}`);
          setRetry(true);
          return;
        }
        storeSignInToken(payload.id_token);
        window.history.replaceState(null, "", "/login");
        window.location.replace("/");
        return;
      }
      setMessage("Opening the sign-in page.");
      const nextVerifier = random(32);
      const nextState = random(16);
      sessionStorage.setItem("eisenberg-verifier", nextVerifier);
      sessionStorage.setItem("eisenberg-state", nextState);
      const url = new URL(`https://${config.tenantId}.ciamlogin.com/${config.tenantId}/oauth2/v2.0/authorize`);
      url.searchParams.set("client_id", config.clientId);
      url.searchParams.set("response_type", "code");
      url.searchParams.set("redirect_uri", window.location.origin + "/login");
      url.searchParams.set("scope", "openid email profile");
      url.searchParams.set("state", nextState);
      url.searchParams.set("code_challenge", await challenge(nextVerifier));
      url.searchParams.set("code_challenge_method", "S256");
      window.location.replace(url.toString());
    };
    run().catch(() => {
      setMessage("Sign-in failed.");
      setRetry(true);
    });
  }, []);

  return (
    <main>
      <h1>eisenberg</h1>
      <p>{message}</p>
      {retry && <button type="button" onClick={() => { window.location.href = "/login"; }}>Sign in again</button>}
    </main>
  );
}
