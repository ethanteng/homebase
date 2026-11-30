import { route } from "../../lib/http.mjs";
import { recordPurchaseRoute } from "../../lib/routes.mjs";

// The landing project reporting the install code a purchase was emailed. See lib/install-codes.mjs.
export const POST = route(recordPurchaseRoute);
