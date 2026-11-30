import { originOf, redirectWithTokens } from "@/lib/auth";
import { NextRequest, NextResponse } from "next/server";
import { rateLimit } from "@/lib/rate-limit";

export async function GET(request: NextRequest) {
  const limited = rateLimit(request, "callback");
  if (limited) return limited;
  const code = request.nextUrl.searchParams.get("code");
  const state = request.nextUrl.searchParams.get("state");
  const expectedState = request.cookies.get("oauth_state")?.value;
  const verifier = request.cookies.get("pkce_verifier")?.value;
  const origin = originOf(request);
  if (!code || !state || state !== expectedState || !verifier) return NextResponse.redirect(new URL("/login?error=oauth", `${origin}/`));

  let response;
  try {
    response = await redirectWithTokens(new URL("/dashboard", origin), new URLSearchParams({
      grant_type: "authorization_code", code, redirect_uri: `${origin}/api/auth/callback`, code_verifier: verifier,
    }));
  } catch {
    response = NextResponse.redirect(new URL("/login?error=token", origin));
  }
  response.cookies.delete("oauth_state");
  response.cookies.delete("pkce_verifier");
  return response;
}
