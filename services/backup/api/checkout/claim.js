import { route } from "../../lib/http.mjs";
import { claimRoute } from "../../lib/routes.mjs";

// How a host's checkout stands, and its household once it's paid. See lib/routes.mjs.
export const POST = route(claimRoute);
