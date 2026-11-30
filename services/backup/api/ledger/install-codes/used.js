import { route } from "../../../lib/http.mjs";
import { recordUseRoute } from "../../../lib/routes.mjs";

// The landing project reporting that the Mac app accepted an install code. See lib/install-codes.mjs.
export const POST = route(recordUseRoute);
