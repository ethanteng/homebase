import { route } from "../../lib/http.mjs";
import { planRoute } from "../../lib/routes.mjs";

// The plan a host's household is on. See lib/routes.mjs.
export const GET = route(planRoute);
