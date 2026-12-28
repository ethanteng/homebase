import { route } from "../../lib/http.mjs";
import { buyRoute } from "../../lib/routes.mjs";

// The price list's form, on its way to Stripe. See lib/routes.mjs.
export const POST = route(buyRoute);
