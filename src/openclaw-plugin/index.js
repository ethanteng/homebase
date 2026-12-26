import { defineChannelPluginEntry } from "openclaw/plugin-sdk/channel-core";
import { setRuntime, uncloud } from "./channel.js";

export default defineChannelPluginEntry({
  id: "uncloud",
  name: "Uncloud",
  description: "Talk to OpenClaw from your Uncloud",
  plugin: uncloud,
  setRuntime,
});
