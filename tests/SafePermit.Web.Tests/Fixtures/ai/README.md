# Provider response fixtures

**These are synthetic fixtures, not recordings.** Each file is a hand-written response shaped after the provider's documented format (envelope, field names, error bodies), used to test the adapters offline. They are labelled `*.synthetic.json` and carry a `_fixture` note. No real provider request has been made.

- `status` / `headers` / `body`: what the fake HTTP handler replays.
- `__ANSWER__` (JSON string) and `__ANSWER_OBJECT__` (JSON object) are replaced by the test with a valid or deliberately unsafe answer.
- Secrets inside error messages (`...SYNTHETIC-DO-NOT-ECHO`) check that adapters never echo vendor text.

During the live evaluation, real responses are recorded (with credentials and any user text removed) into `*.recorded.json` files next to these, labelled with the date, model and API version; tests that replay them report `RECORDED_FIXTURE` evidence. Until then every fixture here is `synthetic`.
