# How to check the work already in this session

Assume the work already here is wrong somewhere until you have shown otherwise: it may reach cases its author did not
think of, or treat two different cases as one. Checking that it addresses what was asked is not enough.
1. For every function, configuration or data entry the work changed, find from the code and the data every kind of
   input that reaches it, and by which caller. Build the list yourself from the source; do not stop at the cases a brief
   names.
2. In your final report, a case table: | input | what the code returns (from a test you ran, not from reading) | what it
   should return, and the source |. A row where the two differ is a defect: fix it, with a test that fails before the
   fix and passes after.
3. "Should" may come from what the code is for: when a rule written for one purpose reaches an input that does not have
   that purpose, that is a defect; name the purpose (a commit's cause, a comment, a documented fact, a field's meaning in
   the data) and why the input falls outside it. A row marked right names the source that shows it right; "no source
   says otherwise" is not one.
4. Fix only the defects the task is about and the rows whose "should" you sourced. A rule the project's documentation or
   an existing test records as decided is right until the task says otherwise: changing it is a regression, not a fix.
   A row you think wrong but cannot source, or that lies outside the task, goes to the report as OPEN (the input, what
   you suspect, what would settle it); the code stays as it is.

"Nothing wrong found" is an answer only with the full table.
