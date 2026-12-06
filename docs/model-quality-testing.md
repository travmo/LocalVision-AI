# Local detection quality regression tests

The speed benchmark checks timing and repeatability; this separate tool checks user-labelled examples of false detections and missed objects. It is intended for an isolated CPU test server with separately obtained models, not production or a public dataset. No model or server inference logic is changed.

Save original unannotated frames locally (not screenshots with AI bounding boxes burned in). Include negative examples, such as yard decorations that are not people, and positive examples of actual people at similar distance and lighting. Include day/night conditions and representative small/distant objects. Label only what is visible and avoid testing solely against negative examples. Keep private images and manifests out of the repository.

Example manifest (illustrative file names, not included images):

```json
[
  {"id": "negative-night-001", "image": "images/negative-night.jpg",
   "labels": {"person": {"max": 0}}},
  {"id": "positive-night-001", "image": "images/positive-night.jpg",
   "labels": {"person": {"min": 1}}}
]
```

Run from the checkout with Python 3.10+ (standard library only):

```sh
python3 devops/utils/evaluate_detection_quality.py \
  --url http://127.0.0.1:32173 \
  --manifest /path/to/private-cases.json \
  --model IPcam-combined --model IPcam-dark --model IPcam-general \
  --confidence 0.70 --output quality-report.json
```

Replace the endpoint with the actual isolated test server address/port if needed. The tool requires a literal private LAN or loopback HTTP IP and explicit port, disables proxies and refuses redirects; it does not verify that the selected endpoint is a development container. The user is responsible for choosing the test instance. It sends original image bytes only to that endpoint. Reports contain case IDs, image hashes, label counts, maximum confidence, timing and pass/fail, not image bytes or paths. Keep reports private if their metadata is sensitive. Exit 1 means one or more model/case combinations failed; no detections in a negative case is a pass, but no detections in a positive case is a failure. Request failure or malformed predictions is not a negative-case pass.

Label constraints are case-insensitive exact label counts; unlisted labels are not evaluated. Bounds check only count and basic prediction response validity, not ground-truth box overlap, object identity, calibrated confidence, dataset representativeness or temporal tracking. The confidence value is the requested API threshold, not a verified calibration. One inference per case/model is a screening test, not a statistically robust accuracy benchmark. Blue Iris static-object filtering is a separate downstream behavior; this tool evaluates raw model output. Add actual labelled samples and establish a baseline before using results to choose or change a model. Do not upload private footage or distribute model weights.
