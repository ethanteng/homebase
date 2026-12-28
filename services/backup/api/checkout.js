import { route } from "../lib/http.mjs";
import { checkoutRoute } from "../lib/routes.mjs";

// A checkout started from a host's Settings. See lib/routes.mjs.
export const POST = route(checkoutRoute);
