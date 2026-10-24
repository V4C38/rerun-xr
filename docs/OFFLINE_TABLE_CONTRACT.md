# Prepared dataframe table contract, version 1

`table_rows_v1` requires `component_rows_v1` and `table_panels`. It adds
`queries/tables.json` with `{ "schema":1, "views":[...] }`. This is an indexed
query representation, not captured pages and not a general inspection store.

Each view is `{view_id,epoch,source_ids,settings,contexts}`. `view_id`, `epoch`,
membership and authored `settings` are the original table descriptor identities;
settings have the native `tables::Settings` shape. Each context is
`{timeline,time_type,navigation_only,range,columns,filters,sparse,latest_at}`.
`range` contains two exact decimal i64 strings. `columns` is the full ordered
native selected schema (`tables::Column`), including authored entity ordering.
The current query timeline is included even when absent from authored selection.
Contexts cover every exported effective timeline; an explicitly authored table
timeline must itself be exported. Runtime range controls cannot exceed this
context's exported bounds. `navigation_only` uses only `@static_navigation`,
range `["0","0"]`, and static rows retain `time:null`.

`sparse` and `latest_at` each contain `cells`, an array of component-directory
file IDs in exactly `columns` order. Sparse cell lanes use exact-time lookup;
latest-at lanes use latest-at lookup and explicit null transitions. Native
preparation computes both modes with the pinned dataframe engine, including
global bootstrap, original static precedence, clears and cross-timeline clock
cells. Equal complete latest-at cells may be delta-compressed. A missing sparse
cell is null. Every native returned row is represented in the appropriate
presence lane even when all selected cells are null.

Each filter is `{selector,candidates,sparse_rows,latest_at_rows}`. `selector` is
null (no filter) or native `{entity_path,component}`. All real component selectors
within table membership are exported, including horizontally hidden and
authored-unselected columns. Selectors are the union across all exported
contexts plus the authored not-null selector, even if its component is absent.
They remain valid on timelines where that component has no source rows; native
candidate/presence lanes preserve empty-page and applicable-clear behavior.
Other unprepared selectors fail explicitly and retain the committed page and
controls; the application does not invent query data for an arbitrary selector.
`candidates` contains the native scanned event clocks
for this selector, including applicable clear clocks. `sparse_rows` and
`latest_at_rows` contain clocks at which the native filtered query actually
returns a row. Filtering changes row inclusion, not the cell values at an
included clock. Column selection never reduces candidate-clock membership.
Filtered-out candidates still advance keyset page cursors.

All referenced lanes use existing RXPK component directories and 40-byte records.
Their directory identity is `timeline_id=context.timeline`, `entity_idx=view_id`
(a derived query-stream owner, not source provenance), and component names unique
within the context. Record time is its query clock; record `row_id` is always
zero and is explicitly a derived index key, never a source RowId. Static tables
use index time zero. All candidate/presence payloads are `bool` vectors with one
true element. Cell payloads are `utf8_text` vectors with exactly one string:
canonical JSON of native `tables::Cell`, with exactly `text,null,instances,
truncated,derived_clear,source_time,source_row_id`. Source times remain JSON i64
integers; original source IDs remain the native `row_` plus 32 hex digits.
UTF-8 previews are at most 512 bytes. Null, original present-empty and derived
clear cells remain distinct. Derived clear has `text:"[]"`, zero instances and
no source time or RowId. Clock columns never fabricate source provenance.

Readers validate catalogue/schema/membership/feature/encoding/lane identities,
index ordering, zero derived keys, payload shape and cell provenance before
publication. Maximums retain native policy: 8 active views, 8192 schema columns,
2048 members, 128 returned rows, 129 scanned candidates, 8 columns and 512 KiB
per page. Query work has 64 MiB payload admission; index scratch has 4 MiB.
The catalogue and reader metadata retain existing 4 MiB JSON/16 MiB metadata
admissions. A query uses bounded neighboring/exact/latest index reads, never a
full-history array. A too-large query fails transactionally with the old page
and controls retained. Native export measures output expansion and memory;
oversize inputs fail explicitly rather than silently reducing source quality.

Runtime controls preserve authored `select` and `entity_order`. Timeline changes
clear runtime range. Only a successful still-current request commits controls.
The existing `RequestTableAsync`, `TablePage`, `TableReceived` and `TableFailed`
interfaces are reused. One active worker and one replaceable pending request per
visible view are bounded across eight tables; source/timeline generations,
visibility, suspension and disposal prevent stale publication.
