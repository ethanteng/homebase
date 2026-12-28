import { route } from "../../../lib/http.mjs";
import { portalRoute } from "../../../lib/routes.mjs";

// Stripe's page for changing a plan or its card. See lib/routes.mjs.
export const POST = route(portalRoute);
