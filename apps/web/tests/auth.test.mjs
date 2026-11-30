// Execute depois de npm run build, a partir de apps/web, com node --test tests/auth.test.mjs.
import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { createServer } from "node:http";
import { test } from "node:test";
import next from "next";

async function listen(server, t) {
  await new Promise(resolve => server.listen(0, "127.0.0.1", resolve));
  t.after(() => new Promise(resolve => server.close(resolve)));
  return `http://127.0.0.1:${server.address().port}`;
}

test("Sessão web atrás do proxy", async t => {
  const origin = "https://easycob.example";
  process.env.WEB_ORIGIN = origin;
  let grant;
  let tokenStatus = 200;
  let tokens;
  const issuer = await listen(createServer(async (req, res) => {
    if (req.url === "/tenant/me" || req.url === "/finance/summary") {
      assert.equal(req.headers.authorization, "Bearer acesso");
      res.end(JSON.stringify(req.url === "/tenant/me" ? { role: 0 } : { receivable: 0, overdue: 0, received: 12.34 }));
      return;
    }
    let body = "";
    for await (const chunk of req) body += chunk;
    grant = { path: req.url, params: new URLSearchParams(body) };
    res.writeHead(tokenStatus, { "Content-Type": "application/json" });
    res.end(JSON.stringify(tokens));
  }), t);
  process.env.API_URL = issuer;
  const app = next({ dev: false });
  await app.prepare();
  t.after(() => app.close());
  const local = await listen(createServer(app.getRequestHandler()), t);
  const get = (path, cookie = "") => fetch(local + path, { headers: { cookie }, redirect: "manual" });
  const location = response => response.headers.get("location");

  assert.equal(location(await get("/dashboard")), "/login");
  assert.equal(location(await get("/dashboard", "refresh_token=inicial")), "/api/auth/refresh");
  const dashboard = await get("/dashboard", "access_token=acesso");
  assert.equal(dashboard.status, 200);
  assert.match(await dashboard.text(), /12,34/);

  for (const provider of ["Keycloak", "Cognito"]) {
    await t.test(provider, async () => {
      const keycloak = provider === "Keycloak";
      delete process.env.KEYCLOAK_ISSUER;
      delete process.env.OIDC_CLIENT_ID;
      if (keycloak) {
        process.env.KEYCLOAK_ISSUER = issuer;
        process.env.OIDC_CLIENT_ID = "web-vps";
      }
      process.env.COGNITO_DOMAIN = issuer;
      process.env.COGNITO_CLIENT_ID = "web-aws";
      const id = keycloak ? "web-vps" : "web-aws";
      const login = await get("/api/auth/login");
      const auth = new URL(location(login));
      const cookies = login.headers.getSetCookie().map(c => c.split(";")[0]).join("; ");
      const verifier = cookies.match(/pkce_verifier=([^;]+)/)[1];
      assert.equal(auth.pathname, keycloak ? "/protocol/openid-connect/auth" : "/oauth2/authorize");
      assert.equal(auth.searchParams.get("client_id"), id);
      assert.equal(auth.searchParams.get("redirect_uri"), origin + "/api/auth/callback");
      assert.equal(auth.searchParams.get("code_challenge_method"), "S256");
      assert.equal(auth.searchParams.get("code_challenge"), createHash("sha256").update(verifier).digest("base64url"));
      const callback = "/api/auth/callback?code=teste&state=" + auth.searchParams.get("state");
      assert.equal(location(await get(callback)), origin + "/login?error=oauth");

      tokenStatus = 200;
      tokens = {};
      const invalid = await get(callback, cookies);
      assert.equal(location(invalid), origin + "/login?error=token");
      assert.doesNotMatch(invalid.headers.get("set-cookie") ?? "", /access_token=/);
      tokens = { access_token: "acesso", refresh_token: "inicial", expires_in: 300 };
      const session = await get(callback, cookies);
      assert.equal(location(session), origin + "/dashboard");
      assert.equal(grant.path, keycloak ? "/protocol/openid-connect/token" : "/oauth2/token");
      assert.equal(grant.params.get("code_verifier"), verifier);
      assert.equal(grant.params.get("redirect_uri"), origin + "/api/auth/callback");
      assert.match(session.headers.get("set-cookie"), /refresh_token=inicial/);
      assert.ok(session.headers.getSetCookie().filter(c => /^(access_token|refresh_token)=/.test(c))
        .every(c => c.includes("Secure") && c.includes("HttpOnly") && c.includes("SameSite=lax")));

      tokens = { access_token: "renovado", expires_in: 300 };
      if (keycloak) tokens.refresh_token = "substituto";
      const renewal = await get("/api/auth/refresh?returnTo=/charges", "refresh_token=inicial");
      assert.equal(location(renewal), origin + "/charges");
      assert.equal(grant.params.get("refresh_token"), "inicial");
      assert.equal(grant.params.get("client_id"), id);
      assert.match(renewal.headers.get("set-cookie"), /access_token=renovado/);
      if (keycloak) assert.match(renewal.headers.get("set-cookie"), /refresh_token=substituto/);
      else assert.doesNotMatch(renewal.headers.get("set-cookie"), /refresh_token=/);
      const fallback = await get("/api/auth/refresh?returnTo=https://outro.example", "refresh_token=inicial");
      assert.equal(location(fallback), origin + "/dashboard");

      assert.equal(location(await get("/api/auth/refresh")), origin + "/login?error=session");
      tokenStatus = 400;
      const expired = await get("/api/auth/refresh", "refresh_token=expirado");
      assert.equal(location(expired), origin + "/login?error=session");
      assert.match(expired.headers.get("set-cookie"), /refresh_token=;/);

      const logout = await get("/api/auth/logout");
      const target = new URL(location(logout));
      assert.equal(target.pathname, keycloak ? "/protocol/openid-connect/logout" : "/logout");
      assert.equal(target.searchParams.get(keycloak ? "post_logout_redirect_uri" : "logout_uri"), origin + "/login");
      assert.match(logout.headers.get("set-cookie"), /access_token=;/);
      assert.match(logout.headers.get("set-cookie"), /refresh_token=;/);
    });
  }
});
