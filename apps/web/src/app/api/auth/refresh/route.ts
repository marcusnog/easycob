import { originOf, redirectWithTokens } from "@/lib/auth";
import { NextRequest, NextResponse } from "next/server";
import { rateLimit } from "@/lib/rate-limit";

export async function GET(request: NextRequest) {
  const limited = rateLimit(request, "refresh", 30);
  if (limited) return limited;
  const refreshToken = request.cookies.get("refresh_token")?.value;
  const origin = new URL(originOf(request));
  const login = new URL("/login?error=session", origin);
  if (!refreshToken) return NextResponse.redirect(login);
  const path = request.nextUrl.searchParams.get("returnTo");
  const target = path?.startsWith("/") && !path.startsWith("//") ? URL.parse(path, origin) : null;
  const destination = target?.origin === origin.origin ? target : new URL("/dashboard", origin);
  try {
    return await redirectWithTokens(destination, new URLSearchParams({
      grant_type: "refresh_token", refresh_token: refreshToken,
    }));
  } catch {
    const response = NextResponse.redirect(login);
    for (const name of ["access_token", "refresh_token"]) response.cookies.delete(name);
    return response;
  }
}
