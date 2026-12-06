# Label OCR eval set

Scores `POST /ai/label-ocr` against the labels in your own pantry: the step's exit criterion is **at least 90% exact
match on serving size, kcal, protein, carbs and fat across 50+ photos, measured before any user edits**
([PLAN.md](../../docs/PLAN.md), Phase 1 step 3). The runner calls `LabelOcrReader` in `Health360.Server`, the same
prompt, effort, schema, validator, repair round and label checks the endpoint uses, so it scores what users get. It
skips only the HTTP layer and the `photo_ai` consent check, which are about a user's photos, not these.

Live runs cost money (about $0.05 a photo on `claude-opus-5-5`, so about $2.50 a run of 50) and need an Anthropic API
key. Nothing here runs in the default test suite: `tests/Health360.Evals.Tests` covers the scoring and checks this
folder (every photo matches its hash and carries no metadata) without calling the API.

## What's in the folder

| Path | What it is |
| --- | --- |
| `manifest.json` | One entry per photo, with the values printed on its label |
| `photos/<id>.jpg` | The photos, upright, at most 2048 px on the longest side, stripped of all metadata |
| `baseline.json` | The run new runs are compared with (a results file; add it after the first good run) |
| `results/` | Local runs (git-ignored) |

## Adding photos

1. Photograph the nutrition panel of 50 or more packaged foods, as you would with the app: the whole table in frame,
   reasonably square on. Mix them: US and EU/UK layouts, per-serving and per-100 columns, some glare, curved packs
   (cans, bottles, bags), small print, dim light, a few at an angle. Add two or three photos with no nutrition label
   at all (the front of a pack), which should come back as unreadable. Shoot JPEG, not HEIF.
2. Put the photos in a folder, named after the product (`oat-crunch.jpg`); the file name becomes the case's id.
   Phone photos are usually larger than the app sends and may be stored sideways, so turn them upright and shrink
   them first, for example with ImageMagick 7 (in a copy of the folder; it overwrites):

   ```sh
   magick mogrify -auto-orient -resize "2048x2048>" -quality 85 *.jpg
   ```

3. Add them. This strips every kind of metadata (EXIF, location, comments), so no location is committed, and records
   each photo's hash:

   ```sh
   dotnet run --project evals/Health360.Evals -- label-ocr add ~/label-photos --format us --conditions glare
   ```

   `--format` (`us`, `eu`, `uk`, `other`) and `--conditions` (`glare`, `curved`, `low-light`, `angled`, `blurry`,
   `small-print`, `cropped`, `multilingual`, `dual-column`, `no-label`) apply to every photo in that folder, so add
   similar photos together or edit them in the manifest afterwards. They only group the results.

4. Fill in `expected` for each case, reading the label itself (not the photo, if the photo is unclear: the expected
   value is what is printed; but if it truly can't be read in the photo, the right answer is `null`). It has the same
   shape as the model's output (`LabelOcrOutput`):

   ```json
   {
     "id": "oat-crunch",
     "photo": "photos/oat-crunch.jpg",
     "sha256": "…written by add…",
     "format": "us",
     "conditions": ["curved"],
     "verified": true,
     "notes": null,
     "expected": {
       "readable": true,
       "productName": "Oat Crunch",
       "servingSizeText": "3/4 cup (30g)",
       "servingSize": 30,
       "servingSizeUnit": "g",
       "perServing": { "energyKcal": 120, "energyKj": null, "protein": 3, "carbohydrate": 24, "fat": 1.5,
                       "fiber": 3, "sugarAlcohols": null, "alcohol": null, "organicAcids": null },
       "per100": null,
       "per100Unit": null,
       "allergens": ["Wheat", "Milk"]
     }
   }
   ```

   The rules are the prompt's: every value as printed, never calculated; `null` for anything not printed (a US label
   has no kJ, most have no per-100 column); `0` for "less than 1 g", "trace" or "0 g"; carbohydrate is the total, not
   sugars; `allergens` only those the label declares. A photo with no label is `"readable": false` with every other
   field `null` and `allergens` empty. Set `verified` to `true` once checked: only verified cases are run and scored.

   Typing 50 labels takes a while. To start from a draft instead, run the unverified photos once and copy the model's
   readings in, then correct every value against the label before marking it verified (a draft tends to anchor you
   to the model's misreads, so read each value off the label, not off the draft):

   ```sh
   dotnet run --project evals/Health360.Evals -- label-ocr run --include-unverified --out /tmp/draft.json
   dotnet run --project evals/Health360.Evals -- label-ocr draft /tmp/draft.json
   ```

5. Check the set (no API calls; CI does this too). Photos with no label don't count toward the 50:

   ```sh
   dotnet run --project evals/Health360.Evals -- label-ocr check --require-exit
   ```

## Running it

```sh
export ANTHROPIC_API_KEY=...        # or Anthropic__ApiKey
dotnet run --project evals/Health360.Evals -c Release -- label-ocr run --require-exit --baseline evals/label-ocr/baseline.json
```

Options: `--model claude-haiku-5-5` to try another model (PLAN.md §6: switch only if accuracy doesn't drop),
`--only id,id` for some photos, `--concurrency N` (default 4), `--out file.json`, `--summary file.md` to append the
report. The results file keeps every reading and label-check finding, and a Markdown report is written beside it.
A call that never reaches the model (a bad key, the network, a rate limit) fails the run, since it says nothing
about accuracy; refusals and invalid answers are the model's and count as missed values. `label-ocr score results.json` scores a saved run again (after correcting an expected value, say) without calling the
API.

The **AI evals** workflow (`.github/workflows/evals.yml`) runs the same thing in GitHub Actions when started by
hand (Actions, AI evals, Run workflow, on the branch to test, with an optional model). It reads the key from the
`ANTHROPIC_API_KEY` repository secret (Settings, Secrets and variables, Actions). On GitHub Free a private repository
has no environment secrets or required reviewers, so any workflow on a branch pushed to this repository could ask for
that secret: give the key a small monthly spend limit in the Claude Console (a workspace of its own with a spend
limit) so a misused key can't cost more than that. Pull requests that change the label prompt, schema, output reading,
label checks or this folder get only the offline check, plus a reminder to run the live eval on the branch before
merging and note the result in the pull request; nothing enforces that, and it measures nothing until the set has
verified photos. The report goes to the job summary and the readings to an artifact.

Once a run is good, make it the baseline: copy its results file to `evals/label-ocr/baseline.json` and commit it. Later
runs fail if a headline value's accuracy, or the share of hallucinated values, gets worse by more than `--max-drop`
percentage points (default 2, about one value in 50: model output varies a little from run to run). Both runs are
scored on the photos they share, against today's expected values; a baseline that shares no photos with the run
fails the comparison. A run with no verified photos fails too: nothing measured is not a pass.

## How it scores

- **Exact match, per value.** Each number is compared exactly as printed. Nutrients count once per column the label
  (or the reading) has, so a label with both columns counts twice. A `null` where the label prints nothing is exact.
  Serving size is exact when both the amount and its unit are.
- **Wrong, missed, hallucinated.** A wrong value is a misread. A missed one is `null` where the label prints a value,
  which the prompt allows when unsure, and the user then types it. A hallucinated one is a value where the label prints
  none, such as a kJ figure calculated from kcal: the prompt forbids it, so it gets its own regression check.
- **Exit criterion.** At least 50 verified photos with a label (no-label photos don't count), and 90% exact on each of `servingSize`, `energyKcal`, `protein`,
  `carbohydrate` and `fat`. A failed call, or a label read as unreadable, counts as missing every value.
- **Doubtful-value flags.** The confirm screen marks values the label checks (`LabelChecks`, in Domain) doubt.
  Recall is the share of misread numbers they flagged; precision the share of flagged numbers that were misread. A
  check names every value it rests on, so precision is low by design: it says how much the user is asked to look at.
- **Readable or not.** Labels read as no label, and no-label photos read as a label, are listed separately.
- Text fields (`servingSizeText`, `productName`, `allergens`) are reported too, ignoring case and spacing and, for
  allergens, order. They aren't part of the exit criterion.
