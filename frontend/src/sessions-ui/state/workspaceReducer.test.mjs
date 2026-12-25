import { test } from "node:test";
import assert from "node:assert/strict";
import { mapServerMessages } from "./sessionPayload.js";
import { sessionTitle } from "../components/format.js";

test("hydrated user messages expose text so session header does not throw", () => {
  const messages = mapServerMessages([{ role: "user", content: "What is the refund window?" }]);
  assert.equal(messages[0].kind, "user");
  assert.equal(messages[0].text, "What is the refund window?");
  assert.equal(sessionTitle(messages), "What is the refund window?");
});

test("hydrated assistant messages expose content for answer rendering", () => {
  const messages = mapServerMessages([
    { role: "user", content: "Hi" },
    { role: "assistant", content: "Hello there" },
  ]);
  assert.equal(messages[1].kind, "assistant");
  assert.equal(messages[1].content, "Hello there");
});

test("malformed server rows normalize to safe defaults", () => {
  const messages = mapServerMessages([{ role: "user" }]);
  assert.equal(messages[0].text, "");
  assert.doesNotThrow(() => sessionTitle(messages));
});