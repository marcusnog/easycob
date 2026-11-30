import { createHash, randomBytes } from "node:crypto";
import { NextResponse } from "next/server";

export function clientId() {
  return process.env.OIDC_CLIENT_ID || required("COGNITO_CLIENT_ID");
}

export function authEndpoint(action: "authorize" | "token" | "logout") {
  const base = process.env.KEYCLOAK_ISSUER?.replace(/\/$/, "");
  if (base) return `${base}/protocol/openid-connect/${action === "authorize" ? "auth" : action}`;
  const domain = required("COGNITO_DOMAIN").replace(/\/$/, "");
  return action === "logout" ? `${domain}/logout` : `${domain}/oauth2/${action}`;
}

export function createAuthorizationRequest(origin: string) {
  const state = randomBytes(24).toString("base64url");
  const verifier = randomBytes(48).toString("base64url");
  const challenge = createHash("sha256").update(verifier).digest("base64url");
  const callback = `${origin}/api/auth/callback`;
  const query = new URLSearchParams({ response_type: "code", client_id: clientId(), redirect_uri: callback, scope: "openid email", state, code_challenge: challenge, code_challenge_method: "S256" });
  return { url: `${authEndpoint("authorize")}?${query}`, state, verifier };
}

export function originOf(request: Request) {
  const configured = process.env.WEB_ORIGIN?.replace(/\/$/, "");
  if (configured) return configured;
  const proto = request.headers.get("x-forwarded-proto") ?? "http";
  return `${proto}://${request.headers.get("host")}`;
}

export function required(name: string) {
  const value = process.env[name];
  if (!value || value.includes("CHANGE_ME")) throw new Error(`${name} não configurado`);
  return value;
}

export async function redirectWithTokens(destination: URL, grant: URLSearchParams) {
  grant.set("client_id", clientId());
  const response = await fetch(authEndpoint("token"), {
    method: "POST",
    headers: { "Content-Type": "application/x-www-form-urlencoded" },
    body: grant,
    cache: "no-store",
  });
  if (!response.ok) throw new Error("Falha na troca de tokens");
  const token = await response.json();
  if (typeof token?.access_token !== "string" || !token.access_token.trim() ||
      !Number.isSafeInteger(token.expires_in) || token.expires_in <= 0 ||
      (token.refresh_token !== undefined && (typeof token.refresh_token !== "string" || !token.refresh_token.trim()))) {
    throw new Error("Resposta de token inválida");
  }
  const redirect = NextResponse.redirect(destination);
  const cookie = { httpOnly: true, sameSite: "lax" as const, secure: destination.protocol === "https:", path: "/" };
  redirect.cookies.set("access_token", token.access_token, { ...cookie, maxAge: token.expires_in });
  if (token.refresh_token) {
    redirect.cookies.set("refresh_token", token.refresh_token, { ...cookie, maxAge: 30 * 24 * 60 * 60 });
  } else if (grant.get("grant_type") === "authorization_code") {
    redirect.cookies.delete("refresh_token");
  }
  return redirect;
}
