import { route } from "../../lib/http.mjs";
import { stripeRoute } from "../../lib/routes.mjs";

// Stripe saying a plan was paid for, changed or ended. See lib/routes.mjs.
export const POST = route(stripeRoute);
