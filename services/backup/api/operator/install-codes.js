import { route } from "../../lib/http.mjs";
import { createInstallCodeRoute, listInstallCodesRoute, revokeInstallCodeRoute } from "../../lib/routes.mjs";

// The operator's install codes for the Mac app. See lib/install-codes.mjs.
export const GET = route(listInstallCodesRoute);
export const POST = route(createInstallCodeRoute);
export const PATCH = route(revokeInstallCodeRoute);
