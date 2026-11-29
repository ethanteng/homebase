import { route } from "../../lib/http.mjs";
import { createInstallCodeRoute } from "../../lib/routes.mjs";

// The operator's install codes for the Mac app. See lib/install-codes.mjs.
export const POST = route(createInstallCodeRoute);
