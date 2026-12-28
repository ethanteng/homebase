import { route } from "../../lib/http.mjs";
import { purchaseCodeRoute } from "../../lib/routes.mjs";

// The code the page after paying shows. See lib/routes.mjs.
export const POST = route(purchaseCodeRoute);
