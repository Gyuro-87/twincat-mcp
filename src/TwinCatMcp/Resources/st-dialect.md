# TwinCAT 3 ST: facts that are often wrong

Checked by compiling on TwinCAT 3.1.4024.78.

## Declarations

- Every declaration starts with its header: `FUNCTION_BLOCK FB_Motor`, `PROGRAM MAIN`, `FUNCTION F_Add : INT`, `INTERFACE I_Drive`, `METHOD PUBLIC Reset : BOOL`, `PROPERTY PUBLIC Level : INT`, `TYPE ST_Data : ... END_TYPE`.
- Inheritance: `FUNCTION_BLOCK FB_Child EXTENDS FB_Base IMPLEMENTS I_Drive`. `FUNCTION_BLOCK ABSTRACT FB_Base` and `METHOD PUBLIC ABSTRACT Run : BOOL` exist; an abstract block cannot be declared as a variable.
- A method returns by assigning its name: `Reset := TRUE;`. A property Get assigns the property name, Set reads it. `THIS^.n` and `SUPER^.Run()` reach the own and the base block.
- `VAR_INST` in a method keeps its value between calls.
- Enumeration with a base type: `TYPE E_Mode : (Idle := 0, Running) UINT; END_TYPE`. With `{attribute 'qualified_only'}` and `{attribute 'strict'}` (the default of a new enum) write `E_Mode.Running`.
- A GVL with `{attribute 'qualified_only'}` (the default of a new GVL) needs the prefix: `GVL_Io.bStart`.
- Arrays: `ARRAY[0..9] OF INT := [1, 2, 8(0)];` (`8(0)` repeats 0 eight times).
- `STRING(80)` uses single quotes `'abc'`; `WSTRING` uses double quotes `"őrző"`. Non-ASCII text belongs in a `WSTRING` or a comment.
- Literals: `T#1S500MS`, `16#FF`, `INT#5`. Pointers and references: `p := ADR(n); p^ := 3;`, `ref REF= n; ref := 4;`.
- Reserved words are not names: `Do`, `ST`, `END_IF`, ... (creating such an object fails with "Name mismatch"). Operators are reserved too: a variable `move` or `s` (`MOVE`; `S=` and `R=` set and reset) gives "Type definition expected" or "Unexpected Token".

## Statements

- Assignment is `:=`; `=` compares. `n = 1;` gives `'(n = 1);' is no valid statement`.
- `RETURN;` has no value.
- `CASE n OF 1: ...; 2, 3: ...; ELSE ... END_CASE`, `FOR i := 0 TO 9 BY 1 DO ... END_FOR`, `IF ... ELSIF ... ELSE ... END_IF`.
- Function blocks are called with their instance: `tWait(IN := bStart, PT := T#1S); IF tWait.Q THEN ...`. `TON`, `R_TRIG` and the like come from `Tc2_Standard`.

## Conversions

- Narrowing is an **error**, not a warning: `nInt := nDint;` gives `Cannot convert type 'DINT' to type 'INT'`. Write `DINT_TO_INT(nDint)`.
- Widening is implicit: `fReal := nInt;` compiles. `TO_REAL(x)` and the like convert from any type.

## Frequent compiler messages

| Message | Usual cause |
|---|---|
| `Identifier 'x' not defined` | not declared, or a GVL or enum value without its prefix |
| `Cannot convert type 'Unknown type: 'x'' to type ...` | follows from the message above; fix that one |
| `Cannot convert type 'A' to type 'B'` | narrowing, or `"text"` (a `WSTRING`) assigned to a `STRING` |
| `';' expected instead of 'x'` | the line **before** misses its `;` |
| `Unexpected Token 'x' found` | syntax, for example `RETURN 1;` |
| `Functionblock X is ABSTRACT and cannot be instantiated` | variable of an abstract block |

- The compiler stops after syntax errors: type errors elsewhere appear only in the next build.
- One mistake often gives two messages. Fix the first, then build again.
- An interface that nothing implements is not checked.
