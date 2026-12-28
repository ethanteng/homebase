import { route } from "../../lib/http.mjs";
import { cancelCheckoutRoute } from "../../lib/routes.mjs";

// A host giving up on a checkout. See lib/routes.mjs.
export const POST = route(cancelCheckoutRoute);
