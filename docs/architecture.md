# How Yours Truly is put together

    src/YoursTruly.Core       pure logic: reading a file of people, normalising it,
                           diffing an import, and choosing who a message goes to
    src/YoursTruly.Messaging  sending over each channel, and the settings file
    src/YoursTruly.Data       EF Core entities, migrations, applying an import, sending
                           a batch and writing down what happened
    src/YoursTruly.App        Avalonia user interface
    tests/YoursTruly.Tests    all of the tests

`Core` depends on nothing but PdfPig — a spreadsheet is read with what .NET already has. `Messaging` depends on `Core`. `Data` depends on
both. Nothing depends on the UI, so every rule below is testable without opening a
window — and the UI itself is tested headless, which is the only way a mistyped binding
gets caught before a user finds it.

## Reading a file of people

This is the hard part, and it is worth knowing why before changing any of it.

Most of it is about PDFs. A **spreadsheet** — a .csv, a .tsv, or the first sheet of an
.xlsx — goes to `SpreadsheetReader` instead, decided by the file's first bytes where they
say (a zip is an .xlsx, `%PDF` is a PDF) and by its extension otherwise. That is not a
reader taught a layout, which the rule below forbids: it is a file format, and a
spreadsheet already knows its rows and columns, which is everything the PDF readers work
to recover. The one question left is the one every reader asks — which row is the
heading — and it is answered by the same rule as a PDF's. Failing that, the columns are
named for what turns out to be in them, and the sheet says the headings are not the
file's own. An old .xls is turned away with directions to save it as .xlsx or CSV.

A report exported as a PDF is a rendered HTML table. The PDF contains no rules, no cell
boundaries, and no reading order that matches the table — pulling the text out linearly
interleaves the columns into nonsense. The only structure available is where each glyph
sits on the page.

Two measured facts drive `PdfTableReader`, and both hold for every file seen so far:

* **Cells are centred vertically within their row, not aligned to its top.** A cell
  wrapping to three lines sits at the row's centre plus and minus one line height; a
  two-line cell sits at plus and minus half of one. So a row's baselines land on a grid
  of *half* the line height, and no cell's first line lines up with any other cell's.
  This is why a row cannot be found by looking for where its name begins.
* **Rows are separated by more vertical space than the lines inside them.** How much
  more differs from file to file.

### Working out where one row ends

How much more used to be a number written down per report, and it was the single thing
stopping Yours Truly reading anything else: a file nobody had measured could not be read at
all. It is now read off the page.

`PdfTableReader.RowBreak` collects the gaps between consecutive lines and looks for two
heaps in them — the small gaps inside a wrapped row, the big gaps between rows. Otsu's
method finds the split, which is the same one-dimensional two-means question as choosing
black from white in a scan.

The trap a relative rule normally falls into is a page where every row is a single line.
There is only one heap, and any split of it cuts rows in half. So the split is
disbelieved unless both heaps hold at least three gaps and at least a fifth of them, and
their averages are at least 1.35x apart. When it is disbelieved the threshold falls back
to **1.55 times the text size** — measured, not guessed: across every file to hand the
lines inside one row sit 0.98 to 1.44 times the text size apart and consecutive rows sit
1.68 to 3.5 times it apart, and nothing observed falls between. On a page with nothing
wrapped on it, that gives one line per row, which is right.

Gaps larger than four times the text size are left out of the reckoning entirely: a
heading, a footer or the end of the table, never a wrapped cell.

### Finding the heading row

`Headings.Detect` is offered each group of lines. A group is the heading row when at
least **two** of its phrases name one of the things a list of people is built around — a
name, an e-mail address, a phone number. Two is the bar, and it is what keeps a smaller
table printed above the real one from claiming the page: a callings table carries a Name
of its own and nothing else recognisable.

Every other phrase on that same row becomes a column too, whatever it says. That is the
whole trick: Yours Truly does not need to know what a Team column or a Unit column is to
give the user the option of importing it as groups.

Details that each cost a debugging session:

* Glyph positions come from the **advance box** (`StartBaseLine`/`EndBaseLine`), not the
  ink bounding box. Ink bounds leave gaps inside a word wide enough to look like spaces,
  which turns `17 Jan` into `1 7 Jan` and breaks every birthday.
* Space glyphs are **kept**, because the files write real spaces and honouring them
  beats inferring every space from a gap.
* Words on the heading row are joined into one heading while they are less than 0.6 of
  the text size apart, so "Phone Number" is one column and not two.
* Phrases on different lines of the heading row are **stacked by x position**, so
  "Preferred" over "Name" is one column called "Preferred Name".
* Headings are detected **one row group at a time**, never merged across a page. One
  export carries a `Name` heading in two different tables on page 1, at x=225.6 and
  x=54.1; merged, the columns run right to left and nothing is readable.
* Body lines are taken **only from below the heading**. That same page prints a smaller
  table above the people, and those rows have names in them.
* A phrase carrying an `@`, or made mostly of digits, is **not** a heading candidate.
  Without that, somebody called `name@example.com` reads as a line naming a person and
  the first row of data is mistaken for the heading row.
* The detected positions must increase left to right or the layout is rejected.
* **The headings name the columns; the body says where they start.** A heading centred
  over its column starts well to the right of the cells under it, so taking edges from
  the headings put every cell's first letters in the column before — and, since
  furniture is judged by the first column's edge, threw every body line away as a
  footer. `Headings.FitToBody` collects the left edge of every run in the body and
  believes an edge that enough different rows start on; each column takes the believed
  edge nearest its heading that lies after the previous heading ends. A left-aligned
  heading is already on that edge, so nothing changes for it. Stacked headings line up
  by their middles as well as their starts, for the same reason.
* A column may be found and its contents **discarded**. One report prints Gender between
  the name and the age. Yours Truly has no use for it, but without an edge there the `F`
  joins the name and everyone reads "Ashdown, Marigold F".
* The lines a cell wrapped over are rejoined **with a space, unless joining them with
  nothing makes an e-mail address or a phone number**. "812 North 700" and "East" are
  two words of one value; a long e-mail wrapped mid-address is not, and a space put back
  between the halves makes something that looks fine on screen right up until the send
  fails. This is decided from the value rather than from which column it came out of,
  which is what lets it work on a file nobody has described.
* Page furniture is recognised by **position**, not by wording: every cell of the first
  column is left-aligned on that column — the edge the cells start on, not the heading —
  so a line starting to the left of it is not in the table. That catches a footer's date, its copyright line and its page number
  without anybody having to list the words, which change with the report and the year.
  What gives a footer away is that it runs on **into** the table across that edge. Text
  left of the table that stops short of it is a column with no heading, not furniture:
  one export prints a `*` beside every name, and treating that as a footer read 8 people
  out of 424. Three patterns are checked as well, for a footer that starts inside the
  table: "Page 2 of 9", a count, and a bare URL. A **bare** page number — "3", "- 3 -",
  "3 of 9" — is dropped only when it is the first or last row on its page. In the middle
  of a table a lone number is somebody's age; under the last row it is the page's, and
  appended to the last person it broke their phone number.

### Putting a split row back together

A cell long enough can push a row's wrapped lines far enough apart to read as a break,
leaving a piece behind that belongs to the row above — or, when the break falls above
the middle of a row whose cells are centred, to the row below. Something has to put it
back, and the first version was far too willing: any row with an empty name cell, or
without a comma in a surname-first file, was appended to the row above wherever it sat.
That merged real people. "Cher" vanished into her neighbour in a file of "Surname,
Given"s; somebody with an address and no name was appended rather than counted as
unnamed; and it depended on which column was the name before the user had said.

A piece now joins a neighbour only when all three hold:

* it carries **no address or number of its own** — a way of reaching somebody is somebody;
* it sits **clearly closer** to that neighbour (under 0.8 of the file's usual gap between
  rows) than rows usually sit to each other, and never across a page;
* none of its text lands in a column where the neighbour **already holds a whole address
  or number**, which nothing continues.

Which column is the name plays no part, so the rule does not depend on a guess the
user has not yet checked.

### When it is not a table but a printed directory

Some files are not tables at all. A ward directory printout is blocks of people laid out
down the page like a phone book: a household heading carrying the surname, the adults
side by side in bands beneath it with their own callings and numbers under each, and the
children in up to three bands below that.

Read as lines it is nonsense — two adults share every line, so their names, their
callings and their numbers all run together and one of them disappears. Read loosely, a
32-page printout of 436 people came back as 161 rows, each one a whole household mashed
into a single name.

Read as **bands** it comes apart cleanly, because a person's name and their details
share an x position and nothing else on the page does. `RecordBlockReader` splits every
line into the runs standing side by side on it, groups those by x, and walks each band
down the page: a name starts a person, and what follows in that band belongs to them
until the next name.

Three text sizes carry the structure and all three are read off the document:

* The **household** size is found by what it says rather than how big it is — it carries
  a surname and a comma, over and over. Going by size alone picks the page header, which
  is bigger and on every page and is not a household.
* The **name** and **detail** sizes are the two commonest below it, larger first. The
  addresses, set between the two, fall out of the reckoning, which is where Yours Truly
  wants them anyway.

Somebody with no email and no phone is still imported. The children are individuals, the
printout lists them, and a number can be added later.

### When there is no table at all

This used to be a line-by-line hunt: search each line for an address and a number, take
whatever is left as the name. It was the worst thing in the importer, because **it never
failed**. It swallowed every file the two readers above it could not manage and imported
whatever fell out, so a file it had misread completely looked exactly like a file it had
read perfectly. Five test layouts holding fifteen people each came back as 15, 5, 11, 15
and 15 people — with names like `COMLINK MESSAGE ADDRESS` — every one of them reporting
no problem at all.

The mistake was reading *lines*. What a page of people actually has is a **repeating
record** — a table row, a card, a form, a stanza — and the layout is the only thing that
varies. `RecordReader` finds the records, on four ideas:

1. **Anchor on the contact details.** An e-mail address announces itself, so *n*
   addresses means *n* records. That alone fixes the counting. A phone number does the
   job where a file carries no addresses.
2. **Give every run to its nearest anchor, in units measured from the anchors
   themselves.** A table's records are wide and short and a grid of cards is neither, so
   the spacing is measured (the median gap between anchors, across and down) rather than
   assumed. That is what lets one rule fit both.
3. **Take the name off the *front* of a run.** A run usually carries the name and then
   something else — `Padme Amidala SW-011`, `Luke Skywalker Tatooine Human` — so asking
   whether a whole run is a name throws those away. `PersonName.LeadingName` takes the
   leading name-shaped words, which is mostly a matter of what a name is *not*: the
   lower-case letter it insists on is what rejects a heading, an id and a `KEY=VALUE`
   without knowing anything about any of them.
4. **Look for the name at the offset the records agree on.** In a repeating layout every
   record puts the name in the same place relative to its address, and the records vote.
   That is what tells a name column from an affiliation column, and what lets a one-word
   name win over the `Rebel Alliance` printed beside it. The search runs over every run
   on the page rather than only the ones this record was awarded — in a two-up directory
   both names on a line sit nearer the left-hand record, and an exclusive carve-up leaves
   the right-hand person nameless.

The order matters and is the reverse of how much each reader knows. A heading row says
what the columns *mean*, which no amount of geometry can work out, so `Table` goes first.
A directory's households carry the hundreds of people with no contact details at all,
whom anchoring would never see, so `RecordBlockReader` goes second. Anchoring is last.

The sheet says `HeadingsFound: false` for both of the lower two, and the import screen
says so out loud, because those columns are Yours Truly's invention and not the file's.

### Failing honestly

A reader that cannot fail is worse than one that does, so each one returns nothing
rather than guessing, and what does come through is counted.

That includes the table reader. A heading row with nothing under it used to come back
as a sheet of no rows: the readers below never ran, and applying that plan would have
marked the whole list as gone. `ReadTable` now returns null when no rows survive, or
when fewer than half of them carry a name or a way of reaching anybody, and the next
reader gets its turn.

A misread loses **names** first: an address survives any misreading because it announces
itself, and a name has no syntax at all. So the number of rows carrying an address or a
number but no name — `Normalizer.Unnamed`, on the plan as `ImportPlan.Unnamed` — is the
honest measure of a bad read, and the import screen prints it. Where it is more than half
the file the read itself is in doubt, and the Import button is withheld rather than
quietly importing the remainder and losing everybody else.

A PDF with nobody findable in it fails loudly with `ImportException`, naming what was
looked for — and naming a scanned picture of a list, which is the failure most worth
calling out: it looks like exactly the right file and has no text in it whatsoever.

The six files in `samples/` — the same fifteen invented people printed as a headingless
table, as cards, as a two-up directory, as forms, as a mainframe dump, and as a proper
nine-column report — are the regression set. They live there rather than under `tests/`
because they are also what somebody is invited to try the app on: one copy, and a sample
that stops importing fails the build. The sixth is the easy case and matters for the
opposite reason to the rest — it has a heading row, so it must keep taking the `Table`
path and keep offering its own nine columns, rather than falling through to the record
reader and coming back with three. None of the six is taught to the reader. **If a
seventh turns up and fails, the answer is not a seventh reader.**

### A file from somewhere else

Every file Yours Truly reads was made by someone else, so it is treated as untrusted
input rather than as a document the user wrote. A file over 50 MB or a PDF over 1,000
pages is refused in plain words before it is parsed — every page is in memory before
any of it is understood, so a document claiming a million pages has to be turned away
before it is opened. A stream that never ends is cut off at the same limit. A
spreadsheet is capped at 100,000 rows and 1,000 columns, an .xlsx's unpacked size at
200 MB, and its XML is read with DTDs prohibited. Reading can be stopped between pages.

The e-mail and phone patterns live once, in `ContactPatterns`, because three copies had
drifted apart and a number one reader found another missed. They run on the
`NonBacktracking` engine — or, the one that needs a lookaround, under a match timeout —
and no line is matched past its first 1,000 characters, so a crafted line cannot make a
pattern take forever.

## What the columns mean

Nothing above decides that. `ContactSheetReader` hands over what the file said;
`FieldGuess` proposes a reading of each heading; the **import screen shows the proposal
and the user has the last word** before anything is written.

That split is what replaced three hand-measured report descriptors, and it also settled
an argument the descriptors could not. One export prints an Age column and fills it on 2
rows of 160: importing it would blank 158 recorded ages to honour 2. That used to be a
judgment written into the code, per report, by whoever had the export in front of them.
It is a drop-down now, which is the right place for a judgment about one file.

A heading nothing recognises defaults to **Groups**: every distinct value in the column
becomes a group and everyone with that value joins it. A Team column makes a group per
team; a Unit column makes one per unit. Where nothing at all reads as a name, the first
unrecognised column is taken for one — a roster headed "Player" or "Scout" names its
people in a word nobody can list in advance, and it is nearly always the first column.

Addresses are read like every other column and then thrown away. Yours Truly posts nothing,
so carrying where people live earns it nothing and costs a directory's worth of home
addresses sitting in a file on a desk.

## What an import may and may not touch

`ImportPlanner` produces an `ImportPlan` — added, updated, deactivated, reactivated,
unchanged — and changes nothing. `ImportService.ApplyAsync` writes it in one
transaction, or not at all.

A file of people issues no stable identifier, so people are matched on their **name**,
folded by `TextFold` so that O'Brien is O’Brien and Zoë is Zoe — the same fold the
search box and the sort use. One person of a name in the file and one on record are the
same person. Where a name belongs to more than one, they are paired by what they share —
a birthday, an e-mail address, a phone number — and **never by the order of the file**,
which is how two John Smiths used to swap addresses. Whatever still cannot be told apart
is left untouched and listed on the plan as `Ambiguous`. The same person listed twice in
one file is merged, with both rows' groups. Somebody new who shares a detail with
somebody who dropped out is offered as `PossiblyRenamed` and never merged.

A cell that is **blank** says the value is gone; a cell holding something that **cannot
be read** — "N/A" for an e-mail, "spring" for a birthday, a number that is not one — says
nothing, and is left alone and counted (`ImportPlan.Unreadable`). Telling those apart is
what stops a re-export in a different date format wiping every birthday.

A plan that would mark people as gone when the file is empty, or when fewer than a fifth
of the list turned up in it, sets `WouldDeactivateMostOfTheList`, and `ApplyAsync`
refuses it until the user confirms (`DeactivationConfirmed`). That is nearly always the
wrong file or the wrong list.

The split that matters:

* **An import owns the fields it is being imported for.** The mapping says which, and
  those are overwritten every time. A field the file carried and left blank is still
  cleared — the file said something about it. A field the file has no column for is left
  alone: silence is not an instruction to blank anything. For addresses and numbers this
  means where messages go: the value the latest file prints is the one used, an imported
  value it no longer prints is never used again, and a value typed in by hand and chosen
  still wins over both.
* **Yours Truly owns** the chosen channels, notes, and any contact details typed in by hand.
  No import may touch them. There are tests for this.
* **Groups are added to and never emptied.** An import puts people into the groups its
  mapping asks for. It never takes anybody out, because the groups are full of people
  put there by hand and a file that does not mention them is not an instruction to
  remove them.

Nobody is ever deleted. Falling out of a file sets `IsActive = false` and
`DeactivatedOn`; reappearing clears both and keeps the original `FirstSeenOn`, the chosen
channels, and every past delivery. The import screen can turn that off for a file that
is a second list rather than the whole of one — adding a committee on top of a roster
must not mark the roster as having left.

## Changes since import

A person has many `ContactPoint`s, each marked `Imported` or `Local`.

The **Changes since import** screen is every contact point that is `Local`, has never
been seen in an imported file, and has not been ticked off by hand. It answers "what
does Yours Truly know that my list does not?", and it exists because of the rule above: a
correction is recorded alongside what the file said rather than over it, so the two stay
visibly out of step until something reconciles them.

Two things reconcile them. `CopiedBackOn` is the user saying they have put the detail
back into wherever the list comes from — which for a spreadsheet nobody will re-export
is the only way it will ever clear. An import carrying the same value clears it on its
own: the existing row is marked as seen rather than duplicated, so the list empties
itself the moment the entry has actually been made.

## Several lists, and no default

A soccer team, a class and a street are three different sets of people with nothing to do
with each other, so they are three database files. The settings remember the name and the
path of each; the rail switches between them; Setup names them, starts them and forgets
them. Forgetting a list never deletes its file.

There is no default list and no default place to keep one. `AppServices.DatabasePath` is
nullable, and null is the ordinary state on a fresh install: a list is the user's
document, and an app that quietly makes one somewhere of its own choosing has decided
something it was not asked to decide. Every screen that reads a list is routed through
`MainWindowViewModel.ShowNoList` when there is none, so no screen needs an empty state of
its own and none can reach a database that is not there.

A path remembered in the settings is opened only if the file is still there. A list on a
drive that is not plugged in, or one somebody moved, leaves the app open and asking —
recreating an empty file over the place where a directory used to be is the worst thing
it could do.

Which list an import writes into is chosen on the import screen, per import, because it
genuinely is a decision per import: an updated roster goes back into the file it came
from, and a different set of people belongs in a file of its own where importing one can
never mark the other as gone. The plan is computed against the chosen list through
`AppServices.ForPlanningAsync`, which makes nothing: a list not there yet is planned
against an empty one in memory, and one that is there is read read-only. Applying the
plan goes through `AppServices.DbAtAsync`, and makes that list the open one.

Opening a file as a list goes through `AppDatabase.Prepare`, which refuses rather than
"fixes" three things: a list made by a newer version, another program's database, and a
file that is not a database. An older list is copied to
`backups/<name>.before-<migration>.db` before it is upgraded. A list that will not open
never stops the app starting; `AppServices.OpenProblem` says why on the no-list screen.

The settings cannot live in any of them, for the obvious reason: a list cannot be the
thing that remembers where the other lists are. They live in `AppPaths.Settings` — the
per-user application-data folder, which is `~/Library/Application Support` on a Mac
rather than the `~/.config` that .NET's `SpecialFolder.ApplicationData` reports there.
The log lives apart from them in `AppPaths.Logs`, so a log folder zipped up for whoever
is helping never carries the passwords.

## Sending

`Audience` turns the directory into a chosen set: filter, sort, and — the part that
matters — **reachability**, which carries a reason rather than a bool. Someone who chose
e-mail and has no e-mail address is named on screen before the send, not dropped
silently during it.

A person's choice is a `ChannelSet`, not a channel, and every channel in it happens.
Somebody who ticks Text and Email gets the message twice, once each way. Two numbers are
therefore worth saying and the summary carries both: how many people hear from you, and
how many messages that is.

`BroadcastService` writes each delivery down as Pending before handing it to the sender,
and updates it as soon as the sender answers. A send that is interrupted half way
therefore leaves an honest record: the messages already sent cannot be unsent, and the
user has to be able to see which those were. A delivery still Pending was in flight when
it stopped and "may have been sent"; a batch with no `SentAt` did not finish. A failure
that belongs to the whole route (`SendOutcome.StopsRoute`) or a route not set up stops
that channel, with one reason, and the others carry on.

Every sender turns its provider's failures into a sentence the user can act on. "535
5.7.8" and "21610" tell the people this app is for exactly nothing; "Gmail needs an app
password, here is where to make one" and "they replied STOP and must text START first"
do. The tests assert the codes themselves never reach the screen.

A call reads the message out by default — Twilio's `<Say>` with a Polly voice — because
that needs nothing doing and is ready the moment the message is written. The user can
instead record themselves, which is warmer and is what a call from a person ought to
sound like: Yours Truly rings them with inline TwiML that records them, Twilio keeps the
recording, and the broadcast plays it back by its Twilio address. A recording, once made,
wins; with neither a recording nor any words, no call is placed, since a call that
connects to silence is worse than none. Passing TwiML inline when a call is created is
what lets a desktop app place calls at all — the usual arrangement needs a public web
server for Twilio to fetch instructions from, which this app has no business running.

Credentials live in a JSON file beside the settings, never inside a list: they are not
directory data and should not ride along in its backups. The file is owner-readable
only, because unlike the directory a Twilio token can be used to spend money.

## Conventions

* Enums are stored **by name**, never by number, so adding a channel cannot renumber
  existing rows. A set of them is stored as its names joined by commas — "email,text" —
  for the same reason.
* Every key is a `Guid` set in the entity's initializer, and every key is configured
  `ValueGeneratedNever()`. Without that, EF reads an already-set key as proof the row
  exists and issues an UPDATE where an INSERT was meant — anything attached through a
  navigation property fails to save, silently at the model level and loudly at runtime.
* `AppSettings` writes out its own `Equals`, because a record compares a list by
  reference and one read back off disk is never the same object as the one written.
  Without it Setup reports unsaved changes the moment it opens, every time.
* Instants are `DateTimeOffset` in the entities, converted to UTC text in SQLite so
  `ORDER BY` and `WHERE` work in SQL instead of in memory.
* A day that a person or a record belongs to is a `DateOnly`, in the user's local
  calendar. Never derive one from an instant.
* After changing an entity: `dotnet dotnet-ef migrations add <Name> -p src/YoursTruly.Data
  -s src/YoursTruly.Data`. The suite fails if the migrations and the model disagree — and
  read what it scaffolds before trusting it, because it matches columns by position.
* Warnings are errors. Run `dotnet test` before committing.
