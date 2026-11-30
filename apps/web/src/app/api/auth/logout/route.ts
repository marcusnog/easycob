import { NextRequest, NextResponse } from "next/server";
import { authEndpoint, clientId, originOf } from "@/lib/auth";

export function GET(request: NextRequest) {
  const redirectParam = process.env.KEYCLOAK_ISSUER ? "post_logout_redirect_uri" : "logout_uri";
  const query = new URLSearchParams({ client_id: clientId(), [redirectParam]: `${originOf(request)}/login` });
  const response = NextResponse.redirect(`${authEndpoint("logout")}?${query}`);
  for (const name of ["access_token", "refresh_token"]) response.cookies.delete(name);
  return response;
}
