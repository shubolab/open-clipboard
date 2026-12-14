import ClipboardCore
import CSQLite
import Foundation

@main
struct ClipboardCoreChecks {
    static func main() throws {
        let suite = ClipboardCoreChecks()
        for (name, check) in [
            ("exact payload and deduplication", suite.testExactPayloadAndDuplicatePersistAcrossConnections),
            ("plain text repeats preserve original clipboard representations", suite.testPlainTextRepeats),
            ("repeated keywords leave room for other search terms", suite.testRepeatedSearchTerms),
            ("long searches check every keyword and match content and metadata", suite.testLongSearchTerms),
            ("picker keywords match title and body within every search page", suite.testPickerSearchScope),
            ("picker search reuses folded titles without matching source names or stale archive indexes", suite.testPickerTitleBoundaries),
            ("history count matches filters across all pages", suite.testHistoryEntryCount),
            ("select-all IDs follow display order, filters and cancellation without decoding summaries", suite.testSelectionIDs),
            ("cancellable history reads preserve sorting, visibility and a stable snapshot during capture", suite.testSearchSnapshots),
            ("database pages sort globally and track list membership, deletion and cancellation", suite.testDatabasePages),
            ("smart list source apps keep the latest usable name and respect history visibility", suite.testSourceApplications),
            ("database text, character counts, titles and imported bodies", suite.testDatabaseText),
            ("database phrase matching across character boundaries", suite.testDatabasePhraseMatching),
            ("long bodies match across the preview index and overflow parts", suite.testLongSearchBodies),
            ("search cards read bounded original text across UTF-8 and link group boundaries", suite.testSearchContext),
            ("text previews find boundary hits, reassemble exact UTF-8 and reject stale pages", suite.testTextPreviewPages),
            ("multiple text items page as a single UTF-8 stream without loading alternate formats", suite.testMultiItemPreview),
            ("match navigation spans empty sections and split words in both directions", suite.testPreviewNavigation),
            ("file search retrieves deep Unicode paths from modern and legacy groups without changing payloads", suite.testFileSearchContext),
            ("file previews keep ordered references and load only the requested live image", suite.testFilePreviewSource),
            ("long body indexes recover and follow adopted archive bodies", suite.testLongSearchBodyRecovery),
            ("copying rich text again fills missing searchable content", suite.testMissingRichTextSearchContent),
            ("link group indexes follow exact recapture, archive restore and bounded maintenance", suite.testGroupedLinkIndexes),
            ("native and imported link groups survive index upgrades, icons and compatibility rules", suite.testLinkGroupUpgrade),
            ("archive merges retain recovered rich search content", suite.testRichSearchContentFromArchive),
            ("sample collision compares exact bytes", suite.testSampledFingerprintCollision),
            ("large text and image captures distinguish same-sized middle changes", suite.testLargeCaptureDuplicates),
            ("large plain-text captures validate alternate encodings and concealment markers", suite.testLargePlainTextAlternates),
            ("large binary captures preserve item boundaries, format bytes, sizes and archive identity", suite.testLargeCaptureBinaryLayout),
            ("large recaptures reuse legacy encodings and quarantine unreadable candidates", suite.testLargeCaptureLegacyPayloads),
            ("capture batch is atomic and ordered", suite.testCaptureBatch),
            ("drop batches preserve order and commit placement with membership and pins", suite.testDroppedBatch),
            ("cross-page summaries and paste selections preserve order, limits, cancellation and atomic recency", suite.testPasteSelection),
            ("delayed reuse preserves newer copies and keeps large selections together", suite.testDelayedReuse),
            ("selective paste reads preserve item boundaries, snapshots and encoded limits", suite.testProjectedPaste),
            ("captured clips and manual list membership commit together", suite.testCapturedListMembership),
            ("capture exclusion types stay private, bounded and current", suite.testCapturedExclusionTypes),
            ("rule samples bound UTF-8 and complete file groups while preserving type order and revisions", suite.testExclusionSample),
            ("exclusion types follow archive recency and optional table migration", suite.testExclusionTypeArchives),
            ("usage statistics count committed capture and reuse across reopen and archive import", suite.testHistoryUsageStatistics),
            ("concurrent usage updates preserve counts and clip deduplication", suite.testConcurrentHistoryUsageStatistics),
            ("list ordering and smart filters", suite.testOrderedManualListsAndSmartFilters),
            ("large list snapshots reuse rows and invalidate on writes and rollback", suite.testListSnapshots),
            ("persistent default smart lists and explicit restoration", suite.testDefaultSmartLists),
            ("database reset is atomic and never reuses history or list IDs", suite.testResetHistory),
            ("deferred payloads preserve format order and reject stale revisions", { _ in try payloadLayoutChecks() }),
            ("binary clipboard format boundaries and malformed layouts", { _ in try suite.testBinaryPayloadRanges() }),
            ("incremental image reads, snapshots and revision validation", suite.testImageParts),
            ("removing the pin collection preserves clips and ordinary memberships", suite.testPinCollectionRemoval),
            ("paging backward through filtered history", suite.testHistoryPagesFromEnd),
            ("collection sort modes, filtered order and relative positioning", suite.testCollectionSortModes),
            ("collection sort mode archive compatibility and migration", suite.testCollectionSortArchiveCompatibility),
            ("pinned manual order, filtered paging and local archive round trip", suite.testPinnedOrder),
            ("PasteNow pinned collection retains manual order across JSON import and export", suite.testNativePinnedCollection),
            ("atomic batch membership preserves manual collection order", suite.testAtomicCollectionMembership),
            ("membership menu reads use a cancellable snapshot during collection changes", suite.testMembershipSnapshots),
            ("smart file extension filters and archive compatibility", suite.testSmartFileExtensions),
            ("composed smart conditions, dates and archive compatibility", suite.testComposedSmartRules),
            ("retention, editing and stable IDs", suite.testPruningAndEditKeepSavedIdentity),
            ("calendar retention, month ends, leap years, DST and exact cutoff", suite.testCalendarRetention),
            ("retention counts visible clips after aging and removes only the oldest excess", suite.testCountRetention),
            ("oversized clips do not displace retainable history", suite.testOversizedClipRetention),
            ("clip titles skip empty lines and preserve creation, editing and import limits", suite.testClipTitles),
            ("hex color recognition, historical display and text editing", suite.testHexColors),
            ("text edits preserve metadata and reject stale or expired selections", suite.testGuardedTextEdit),
            ("selective text reads and revision-checked saves ignore unrelated large formats", suite.testIndexedTextEdit),
            ("image edits preserve identity and reject stale results", suite.testReplaceImage),
            ("single-page image group edits, combined limits, privacy and revision conflicts", suite.testReplaceImagePage),
            ("reversible batch deletion", suite.testReversibleBatchDeletion),
            ("example creation skips duplicates and respects count and byte budgets atomically", suite.testExampleCreation),
            ("example undo protects changed clips and preserves ordinary deletion undo", suite.testExampleUndo),
            ("history removal, undo, search and recopy of collection members", suite.testHistoryVisibility),
            ("history cleanup preserves hidden clips and saves aged collection members", suite.testHistoryVisibilityRetention),
            ("local and PasteNow archive round trips retain effective history visibility", suite.testHistoryVisibilityArchives),
            ("unreadable payload quarantine", suite.testUnreadablePayloads),
            ("damaged database replacement preserves original", suite.testHistoryLocationRecovery),
            ("original data export preserves bytes and item boundaries", suite.testOriginalDataExport),
            ("link title cannot overwrite a stale or manual title", suite.testLinkTitleUpdates),
            ("PasteNow migration separates source lists from the retention collection", suite.testPasteNowMigrationCollectionIdentity),
            ("PasteNow smart migration retains composition and native date boundaries", suite.testPasteNowSmartListMigration),
            ("PasteNow smart text and suffix keep their original matching data", suite.testPasteNowSmartTextAndSuffix),
            ("PasteNow smart types match either exact identifier across archives", suite.testPasteNowSmartTypes),
            ("PasteNow exclusion migration decodes bounded native rules without losing clips", suite.testPasteNowExclusions),
            ("PasteNow export uses native JSON and round-trips exact clipboard rows and memberships", suite.testPasteNowExportInteroperability),
            ("PasteNow list and pin exports isolate memberships, sources and exclusions", suite.testScopedPasteNowExport),
            ("PasteNow export includes exclusions only when supplied and round-trips a rules-only file", suite.testPasteNowExportExclusions),
            ("archive duplicates preserve custom titles and refresh source", suite.testArchiveDuplicateSourceWithCustomTitle),
            ("archive counts reflect committed rows, restored deletions and later retention", suite.testArchiveCounts),
            ("archive round trip and repeated import", suite.testArchiveRoundTripAndIdempotentImport)
        ] {
            let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
            try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
            defer { try? FileManager.default.removeItem(at: directory) }
            do {
                try check(directory)
            } catch {
                FileHandle.standardError.write(Data("FAIL \(name): \(error)\n".utf8))
                throw error
            }
            print("PASS \(name)")
        }
    }

    private struct CheckFailure: LocalizedError {
        let reason: String
        var errorDescription: String? { reason }
    }

    private func expectEqual<T: Equatable>(_ actual: T, _ expected: T, line: Int = #line) throws {
        guard actual == expected else { throw CheckFailure(reason: "line \(line): expected \(String(describing: expected)), got \(String(describing: actual))") }
    }

    private func expect(_ condition: Bool, line: Int = #line) throws {
        guard condition else { throw CheckFailure(reason: "line \(line): condition failed") }
    }

    private func expectError(_ operation: () throws -> Void, line: Int = #line) throws {
        do { try operation() } catch { return }
        throw CheckFailure(reason: "line \(line): expected an error")
    }

    private func unwrap<T>(_ value: T?, line: Int = #line) throws -> T {
        guard let value else { throw CheckFailure(reason: "line \(line): value was nil") }
        return value
    }

    private func plain(_ text: String, date: Date = .now, source: String = "com.example.writer") -> ClipDraft {
        .init(kind: .text, title: String(text.prefix(32)), text: text, sourceApp: "Test Writer", sourceBundleID: source,
              payload: .init(items: [.init(representations: [.init(type: "public.utf8-plain-text", data: Data(text.utf8))])]),
              createdAt: date)
    }

    private func testPasteSelection(_ directory: URL) throws {
        let url = directory.appendingPathComponent("history.sqlite")
        let store = try HistoryStore(url: url)
        let now = Date.now
        let drafts = (0..<943).map { plain("selection-\($0)", date: now.addingTimeInterval(-Double($0 + 30))) }
        let ids = try store.recordBatch(drafts)
        let order = Array(ids.reversed())
        let expected = drafts.reversed().map(\.payload)
        let rows = try store.entries(limit: ids.count)
        let limit = rows.reduce(0) { $0 + $1.byteCount }
        let token = HistorySearchCancellation()
        let repeated = [ids[13], ids[13]] + order + [ids[13]]
        let selection = try unwrap(store.summaries(for: repeated, cancellation: token))
        try expectEqual(selection.map(\.id), repeated)
        try expectEqual(selection, [rows[13], rows[13]] + Array(rows.reversed()) + [rows[13]])
        try expectEqual(try store.summaries(for: [], cancellation: token), [])
        try expectEqual(try store.summaries(for: order + [Int64.max], cancellation: token), nil)
        try expectEqual(try store.payloads(for: order, maximumEncodedBytes: limit), expected)
        try expectEqual(try store.payloads(for: order, maximumEncodedBytes: limit,
                                           cancellation: HistorySearchCancellation()), expected)
        var streamed: [ClipboardPayload] = []
        let complete = try store.visitPayloads(for: order, maximumEncodedBytes: limit, cancellation: token,
                                               projecting: nil) { value in
            if streamed.isEmpty { try store.stageDeletion([ids[0]]) }
            streamed.append(value)
        }
        try expect(complete)
        try expectEqual(streamed, expected)
        try expectEqual(try store.visitPayloads(for: order, maximumEncodedBytes: limit, cancellation: token,
                                                projecting: nil) { _ in }, false)
        try expect(try store.undoDeletion())
        let stop = HistorySearchCancellation()
        var visits = 0
        do {
            _ = try store.visitPayloads(for: order, maximumEncodedBytes: limit, cancellation: stop,
                                        projecting: nil) { _ in
                visits += 1
                stop.cancel()
            }
            throw CheckFailure(reason: "A cancelled conversion must stop inside its current batch")
        } catch is CancellationError {}
        try expectEqual(visits, 1)
        try expectEqual(try store.payloads(for: [], maximumEncodedBytes: 0), [])
        try expectEqual(try store.payloads(for: [ids[0], -1], maximumEncodedBytes: limit), nil)
        do {
            _ = try store.payloads(for: order, maximumEncodedBytes: limit - 1)
            throw CheckFailure(reason: "Oversized selections should not be silently truncated")
        } catch HistoryStoreError.selectionTooLarge {}
        let one = try unwrap(store.entry(for: ids[0])).byteCount
        try expectError { _ = try store.payloads(for: [ids[0], ids[0]], maximumEncodedBytes: one) }
        let cancellation = HistorySearchCancellation()
        cancellation.cancel()
        do {
            _ = try store.summaries(for: repeated, cancellation: cancellation)
            throw CheckFailure(reason: "A cancelled selection should not return any summaries")
        } catch is CancellationError {}
        do {
            _ = try store.payloads(for: ids, maximumEncodedBytes: limit, cancellation: cancellation)
            throw CheckFailure(reason: "A cancelled selection should not start a read")
        } catch is CancellationError {}
        try store.stageDeletion([ids[421]])
        try expectEqual(try store.summaries(for: order, cancellation: token), nil)
        try expectEqual(try store.payloads(for: ids, maximumEncodedBytes: limit, cancellation: HistorySearchCancellation()), nil)
        try expect(try store.undoDeletion())
        try expectEqual(try store.summaries(for: repeated, cancellation: token), selection)
        let raw = try openFixtureConnection(url)
        defer { sqlite3_close(raw) }
        try fixtureSQL(raw, """
            CREATE TRIGGER prevent_partial_reorder BEFORE UPDATE OF created_at ON clips
            WHEN OLD.id = \(ids[87])
            BEGIN SELECT RAISE(ABORT, 'Test interruption during reorder'); END
            """)
        let before = try store.entries(pinnedFirst: false, limit: ids.count)
        try expectError { try store.touch(order, at: now) }
        try expectEqual(try store.entries(pinnedFirst: false, limit: ids.count), before)
        try fixtureSQL(raw, "DROP TRIGGER prevent_partial_reorder")
        try store.touch(order + [order[0]], at: now)
        try expectEqual(try store.entries(pinnedFirst: false, limit: ids.count).map(\.id), order)
        try fixtureSQL(raw, "UPDATE clip_payloads SET data = X'FF' WHERE clip_id = \(ids[0])")
        // Summary selection does not decode an invalid payload or quarantine it.
        try expectEqual(try store.summaries(for: ids, cancellation: token)?.map(\.id), ids)
        try expectError { _ = try store.payloads(for: ids, maximumEncodedBytes: limit, cancellation: HistorySearchCancellation()) }
        try expectEqual(try store.summaries(for: ids, cancellation: token), nil)
        try expect(try store.entry(for: ids[0]) == nil)
        try expect(try store.entry(for: ids[1]) != nil)
    }

    private func testDelayedReuse(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let now = Date(timeIntervalSince1970: 1_800_000_000)
        let old = now.addingTimeInterval(-40)
        let ids = try store.recordBatch((0..<300).map { plain("reuse-\($0)", date: old) })
        let prior = try store.record(plain("just before", date: now.addingTimeInterval(-0.01)))
        let later = now.addingTimeInterval(2)
        let newer = try store.record(plain("reuse-14", date: later))
        try expectEqual(newer, ids[14])
        try store.touch(newer, at: now)
        try expectEqual(try store.entry(for: newer)?.createdAt, later)
        try store.touch([ids[0]] + ids, at: now)
        let results = try store.entries(pinnedFirst: false, limit: ids.count + 1)
        try expectEqual(results.map(\.id), [newer] + ids.filter { $0 != newer } + [prior])
        try expectEqual(results.first?.createdAt, later)
        try expectEqual(results[1].createdAt, now)
    }

    private func testProjectedPaste(_ directory: URL) throws {
        let url = directory.appendingPathComponent("history.sqlite")
        let store = try HistoryStore(url: url), writer = try HistoryStore(url: url)
        let text = ClipboardRepresentation(type: "public.utf8-plain-text", data: Data("First".utf8))
        let image = ClipboardRepresentation(type: "public.png", data: Data(repeating: 7, count: 70_000))
        let other = ClipboardItem(representations: [.init(type: "public.tiff", data: Data([1, 2, 3]))])
        let mixed = ClipboardPayload(items: [.init(representations: [image, text]), other])
        let id = try store.record(.init(kind: .text, title: "First", text: "First", payload: mixed))
        let size = try unwrap(store.entry(for: id)).byteCount
        let short = try store.record(plain("Short"))
        let raw = try openFixtureConnection(url)
        defer { sqlite3_close(raw) }
        // Older records lack a layout index. Read their binary structure in the selection snapshot.
        try fixtureSQL(raw, "DELETE FROM clip_payload_layouts WHERE clip_id = \(id)")
        do {
            _ = try store.payloads(for: [id, id], maximumEncodedBytes: size * 2 - 1,
                                   cancellation: HistorySearchCancellation()) { _, _, _, _ in other }
            throw CheckFailure(reason: "Duplicated clips must count their original encoded bytes twice")
        } catch HistoryStoreError.selectionTooLarge {}
        let token = HistorySearchCancellation()
        do {
            _ = try store.payloads(for: [id], maximumEncodedBytes: size, cancellation: token) { _, _, _, read in
                token.cancel()
                _ = try read(0)
                throw CheckFailure(reason: "A cancelled projection should stop before reading image data")
            }
            throw CheckFailure(reason: "A cancelled projection returned a selection")
        } catch is CancellationError {}

        // Force a second SQL batch after another connection replaces the large row.
        let ids = [id] + Array(repeating: short, count: 400) + [id]
        var visits: [[String]] = []
        let result = try store.payloads(for: ids, maximumEncodedBytes: .max,
                                        cancellation: HistorySearchCancellation()) { row, types, sizes, read in
            try self.expectEqual(sizes, types.count == 2 ? [70_000, 5] : [3])
            try self.expectEqual(row, id)
            if visits.isEmpty { try self.expect(try writer.editText("Changed", id: id)) }
            visits.append(types)
            guard let index = types.firstIndex(of: text.type) else { return nil }
            return ClipboardItem(representations: [.init(type: types[index], data: try read(index))])
        }
        let projected = ClipboardPayload(items: [.init(representations: [text]), other])
        let itemTypes = mixed.items.map { $0.representations.map(\.type) }
        try expectEqual(visits, itemTypes + itemTypes)
        try expectEqual(result, [projected] + Array(repeating: plain("Short").payload, count: 400) + [projected])
        try expectEqual(try store.payload(for: id), plain("Changed").payload)

        // Valid records with more than 32 formats fall back to full decoding.
        let extras = (0..<32).map { ClipboardRepresentation(type: "test.format.\($0)", data: Data()) }
        let wide = ClipboardPayload(items: [.init(representations: [image] + extras)])
        let wideID = try store.record(.init(kind: .image, title: "Wide", payload: wide))
        let fallback = try store.payloads(for: [wideID], maximumEncodedBytes: .max,
                                          cancellation: HistorySearchCancellation()) { _, _, _, _ in nil }
        try expectEqual(fallback, [wide])

        // Stale summary byte counts must not hide an oversized or unreadable replacement.
        try fixtureSQL(raw, "UPDATE clip_payloads SET data = zeroblob(70000) WHERE clip_id = \(id)")
        do {
            _ = try store.payloads(for: [id], maximumEncodedBytes: 69_999,
                                   cancellation: HistorySearchCancellation()) { _, _, _, _ in nil }
            throw CheckFailure(reason: "An oversized replacement was accepted")
        } catch HistoryStoreError.selectionTooLarge {}
        do {
            _ = try store.payloads(for: [id], maximumEncodedBytes: 70_000,
                                   cancellation: HistorySearchCancellation()) { _, _, _, _ in nil }
            throw CheckFailure(reason: "A damaged large payload was accepted")
        } catch HistoryStoreError.unreadablePayload {}
        try expect(try store.entry(for: id) == nil)
        try expect(try store.entry(for: short) != nil)
    }

    private func testRepeatedSearchTerms(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let match = try store.record(plain("beta then café"))
        _ = try store.record(plain("only cafe"))
        let query = String(repeating: " CAFE\nCafé\t", count: 20) + "beta"
        try expectEqual(try store.entries(search: query).map(\.id), [match])
        let list = try store.createList(name: "Matching", rule: .init(search: query))
        try expectEqual(try store.entries(listID: list).map(\.id), [match])

        let composed = "\u{AC00}"
        let decomposed = "\u{1100}\u{1161}"
        _ = try store.record(plain(composed + " only"))
        _ = try store.record(plain(decomposed + " only"))
        let both = try store.record(plain("\(composed) \(decomposed)"))
        try expectEqual(try store.entries(search: "\(composed) \(decomposed)").map(\.id), [both])
    }

    private func testLongSearchTerms(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let alphabet = Array("0123456789abcdefghijklmnopqrstuvwxyz")
        let words = (0..<1_100).map { String([alphabet[$0 / alphabet.count], alphabet[$0 % alphabet.count]]) }
        let prefix = words.joined(separator: " ")
        let suffix = "needle%_\0tail"
        let query = prefix + " \(suffix) CAFÉ"
        let complete = try store.record(plain("\(prefix) \(suffix)", source: "com.example.cafe"))
        _ = try store.record(plain(prefix + " cafe"))
        _ = try store.record(plain(prefix + " \(suffix) extra"))
        try expectEqual(try store.entries(search: query).map(\.id), [complete])

        let list = try store.createList(name: "Long rule", rule: .init(matchMode: .all, conditions: [
            .sourceApps(["com.example.cafe"]), .historySearch(query), .kinds([.text])
        ]))
        try expectEqual(try store.entries(search: "CAFE", listID: list, fromEnd: true).map(\.id), [complete])
    }

    private func testPickerSearchScope(_ directory: URL) throws {
        let url = directory.appendingPathComponent("history.sqlite")
        let store = try HistoryStore(url: url)
        let earlier = Date(timeIntervalSince1970: 1_750_000_000)
        let terms = (1...18).map { "word\($0)" }.joined(separator: " ")
        let match = try store.record(plain("Coöperate Ｗｉｄｅ \(terms)", date: earlier, source: "com.example.writer"))
        try store.rename(match, title: "Title\nRésumé%_\0tail")
        let metadataOnly = try store.record(plain("Cooperate Wide \(terms)", date: earlier.addingTimeInterval(1),
                                                  source: "com.example.résumé%_\0tail"))

        let keywords = "resume%_\0tail\tCOOPERATE\u{3000}wide"
        try expectEqual(try store.entries(search: keywords).map(\.id), [metadataOnly, match])
        try expectEqual(try store.entries(search: keywords, searchScope: .titleAndBody).map(\.id), [match])
        try expectEqual(try store.entries(search: "Test Writer", searchScope: .titleAndBody).count, 0)
        try expectEqual(try store.entries(search: "\"Cooperate\"", searchScope: .titleAndBody).count, 0)

        let list = try store.createList(name: "Writer", rule: .init(matchMode: .all, conditions: [
            .sourceApps(["com.example.writer"]), .historySearch("Test Writer")
        ]))
        let reopened = try HistoryStore(url: url)
        let longQuery = "\(terms) \(keywords)"
        try expectEqual(try reopened.entries(search: longQuery, searchScope: .titleAndBody,
                                             listID: list, limit: 1, fromEnd: true).map(\.id), [match])
        try expectEqual(try reopened.entries(search: longQuery, searchScope: .titleAndBody,
                                             limit: 1, offset: 1, fromEnd: true).count, 0)
    }

    private func testPickerTitleBoundaries(_ directory: URL) throws {
        let source = try HistoryStore(url: directory.appendingPathComponent("source.sqlite"))
        let text = "Remaining body"
        let id = try source.record(ClipDraft(kind: .text, title: "Old heading", text: text,
                                             sourceApp: "SourceOnly\n中文来源", sourceBundleID: "org.example.exclusive",
                                             payload: plain(text).payload))
        let title = "🔎设计 Résumé\0尾部１２７ Ｆ"
        try source.rename(id, title: title)
        func check(_ store: HistoryStore, _ expectedID: Int64) throws {
            for term in ["设计", "resume\0尾部127", "尾部127", "F remaining", "🔎设计"] {
                try expectEqual(try store.selectionIDs(search: term, searchScope: .titleAndBody,
                                                       cancellation: .init()), [expectedID])
                try expectEqual(try store.countEntries(search: term, searchScope: .titleAndBody), 1)
            }
            for term in ["sourceonly", "中文来源", "exclusive"] {
                try expectEqual(try store.countEntries(search: term), 1)
                try expectEqual(try store.entries(search: term, searchScope: .titleAndBody).count, 0)
            }
        }
        try check(source, id)
        let archive = directory.appendingPathComponent("archived.ocarchive")
        try source.exportArchive(to: archive)
        let handle = try openFixtureConnection(archive)
        try fixtureSQL(handle, "UPDATE clips SET search_metadata = 'stale' || char(10) || 'other' || char(10)")
        sqlite3_close(handle)
        let imported = try HistoryStore(url: directory.appendingPathComponent("imported.sqlite"))
        try imported.importArchive(from: archive)
        let restored = try unwrap(imported.entries().first)
        try check(imported, restored.id)
        try expectEqual(try imported.countEntries(search: "stale"), 0)
        try imported.rename(restored.id, title: "一行\nCafé\n文档")
        try expectEqual(try imported.countEntries(search: "cafe 文档", searchScope: .titleAndBody), 1)
        try expectEqual(try imported.countEntries(search: "设计", searchScope: .titleAndBody), 0)

        // Legacy writers did not always provide the title/source separator.
        let old = try openFixtureConnection(imported.url)
        try fixtureSQL(old, "UPDATE clips SET title = 'FÓLDER', search_metadata = ''")
        sqlite3_close(old)
        try expectEqual(try imported.countEntries(search: "folder", searchScope: .titleAndBody), 1)
    }

    private func testLongSearchBodies(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let boundary = String(repeating: "a", count: 131_068) + "FirstBoundary "
        let phrase = "second boundary"
        let middle = String(repeating: "b", count: 262_137 - boundary.utf8.count) + phrase
        let words = (1...20).map { "part\($0)match" }
        let body = boundary + middle + words.map { String(repeating: "z", count: 19_000) + " \($0)" }.joined()
            + " CAFÉ%_\0Tail"
        let id = try store.record(plain(body))
        try store.rename(id, title: "RÉSUMÉ")
        let longQuery = (words + ["resume", "firstboundary", "cafe%_\0tail"]).joined(separator: " ")
        try expectEqual(try store.entries(search: longQuery, searchScope: .titleAndBody, fromEnd: true).map(\.id), [id])
        try expectEqual(try store.countEntries(search: longQuery, searchScope: .titleAndBody,
                                               cancellation: HistorySearchCancellation()), 1)
        try expectEqual(try store.entries(search: longQuery + " missing", searchScope: .titleAndBody).count, 0)
        try expectEqual(try store.entries(search: "cafe%_\0tail").map(\.id), [id])
        let list = try store.createList(name: "Across parts", rule: .init(matchMode: .all, conditions: [.containsText(phrase)]))
        try expectEqual(try store.entries(listID: list).map(\.id), [id])

        try store.editText("New body", id: id)
        try expectEqual(try store.entries(search: "FirstBoundary", searchScope: .titleAndBody).count, 0)
        try expectEqual(try store.entries(listID: list).count, 0)
    }

    private func testHistoryEntryCount(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let date = Date(timeIntervalSince1970: 1_750_000_000)
        let ids = try store.recordBatch((0..<96).map { index in
            plain("Recorded café sample \(index)", date: date.addingTimeInterval(Double(index)))
        })
        let manual = try store.createList(name: "Saved samples", sortMode: .manual)
        try store.setMembership(true, entryIDs: [ids[0], ids[75], ids[95]], listID: manual)
        try store.setPinned(true, entryIDs: [ids[0], ids[75], ids[95]])
        try store.reorderPinned([ids[0], ids[95], ids[75]])
        try store.setHiddenFromHistory(true, entryIDs: [ids[75]])
        try store.stageDeletion([ids[95]])

        try expectEqual(try store.entries(search: "CAFE", limit: 80).count, 80)
        try expectEqual(try store.countEntries(search: "CAFE"), 95)
        try expectEqual(try store.countEntries(excludingHiddenFromHistory: true), 94)
        try expectEqual(try store.countEntries(search: "Test Writer"), 95)
        try expectEqual(try store.countEntries(search: "Test Writer", searchScope: .titleAndBody), 0)
        try expectEqual(try store.countEntries(kind: .image), 0)
        try expectEqual(try store.countEntries(listID: manual, pinnedOnly: true), 2)
        try expectEqual(try store.countEntries(listID: manual, pinnedOnly: true, since: date.addingTimeInterval(70)), 1)
        try expectEqual(try store.countEntries(listID: manual, excludingHiddenFromHistory: true), 1)
        try expectEqual(try store.countEntries(pinnedOnly: true), 2)
        try expectEqual(try store.countEntries(listID: Int64.max), 0)
        try expectEqual(try store.countEntries(pasteNowUniformType: "invalid type"), 0)

        let smart = try store.createList(name: "Writer text", rule: .init(matchMode: .all, conditions: [
            .pasteNowUniformType("public.text"), .sourceApps(["com.example.writer"])
        ]))
        try expectEqual(try store.countEntries(search: "CAFE", searchScope: .titleAndBody, listID: smart,
                                              since: date.addingTimeInterval(90)), 5)
        try expect(try store.undoDeletion())
        try expectEqual(try store.countEntries(listID: manual), 3)

        let cancellation = HistorySearchCancellation()
        cancellation.cancel()
        do {
            _ = try store.countEntries(search: "CAFE", cancellation: cancellation)
            throw CheckFailure(reason: "a cancelled count produced a result")
        } catch is CancellationError {}
    }

    private func testSelectionIDs(_ directory: URL) throws {
        let url = directory.appendingPathComponent("selection.sqlite")
        let store = try HistoryStore(url: url)
        let start = Date(timeIntervalSince1970: 1_750_000_000)
        let ids = try store.recordBatch((0..<110).map { index in
            plain("Café sample \(index)", date: start.addingTimeInterval(Double(index / 2)))
        })
        let manual = try store.createList(name: "Manual", sortMode: .manual)
        let order = [ids[3], ids[80], ids[0]]
        let pins = [ids[0], ids[3], ids[80]]
        try store.setMembership(true, entryIDs: order, listID: manual)
        try store.reorderMemberships(order, listID: manual)
        try store.setPinned(true, entryIDs: pins)
        try store.reorderPinned(pins)
        try store.setHiddenFromHistory(true, entryIDs: [ids[3]])
        try store.stageDeletion([ids[109]])

        let request = HistorySearchCancellation()
        try expectEqual(try store.selectionIDs(), try store.entries().map(\.id))
        try expectEqual(try store.selectionIDs(pinnedFirst: false, limit: 101, cancellation: request),
                        Array(ids.dropLast().reversed().prefix(101)))
        try expectEqual(try store.selectionIDs(limit: 0), [])
        try expectEqual(try store.selectionIDs(limit: -1), [])
        try expectEqual(try store.selectionIDs(listID: manual, cancellation: request), order)
        try expectEqual(try store.selectionIDs(pinnedOnly: true, cancellation: request), pins)
        try expectEqual(try store.selectionIDs(search: "CAFE", listID: manual), [ids[80], ids[3], ids[0]])
        try expectEqual(try store.selectionIDs(search: "sample", pinnedOnly: true, excludingHiddenFromHistory: true),
                        [ids[80], ids[0]])
        try expectEqual(try store.selectionIDs(search: "Test Writer", searchScope: .titleAndBody), [])
        let since = start.addingTimeInterval(1)
        let filtered = try store.entries(search: "CAFE", searchScope: .titleAndBody, kind: .text,
                                         pasteNowUniformType: "public.text", pinnedFirst: false, since: since,
                                         limit: 200, excludingHiddenFromHistory: true, cancellation: request)
        try expectEqual(filtered.count, ids.count - 4)
        try expectEqual(try store.selectionIDs(search: "CAFE", searchScope: .titleAndBody, kind: .text,
                                              pasteNowUniformType: "public.text", pinnedFirst: false, since: since,
                                              limit: 200, excludingHiddenFromHistory: true, cancellation: request),
                        filtered.map(\.id))
        let page = try store.pageContaining(filtered[81].id, search: "CAFE", searchScope: .titleAndBody, kind: .text,
                                            pasteNowUniformType: "public.text", pinnedFirst: false, since: since,
                                            limit: 11, excludingHiddenFromHistory: true, cancellation: request)
        try expectEqual(page.offset, 76)
        try expectEqual(page.rows, Array(filtered[76...86]))
        let gridPage = try store.pageContaining(ids[55], pinnedFirst: false, limit: 81, alignment: 2, cancellation: request)
        try expectEqual(gridPage.offset, 12)
        try expectEqual(gridPage.rows[41].id, ids[55])
        try expectEqual(try store.pageContaining(ids[80], listID: manual, limit: 3, cancellation: request).rows.map(\.id),
                        order)
        try expectEqual(try store.pageContaining(ids[80], pinnedOnly: true, limit: 3, cancellation: request).rows.map(\.id),
                        Array(pins.suffix(2)))
        for unavailable in [ids[3], ids[109], Int64.max] {
            try expect(try store.pageContaining(unavailable, limit: 81, excludingHiddenFromHistory: true,
                                               cancellation: request).rows.isEmpty)
        }
        try expect(try store.pageContaining(ids[3], search: "absent", limit: 81, cancellation: request).rows.isEmpty)

        request.cancel()
        do {
            _ = try store.pageContaining(ids[0], limit: 81, cancellation: request)
            throw CheckFailure(reason: "cancelled preview located a page")
        } catch is CancellationError {}
        do {
            _ = try store.selectionIDs(cancellation: request)
            throw CheckFailure(reason: "cancelled selection returned IDs")
        } catch is CancellationError {}
        #if DEBUG
        let interrupt = HistorySearchCancellation { $0.cancel() }
        do {
            _ = try store.selectionIDs(search: "sample", cancellation: interrupt)
            throw CheckFailure(reason: "interrupted selection returned partial IDs")
        } catch is CancellationError {}
        #endif

        // A summary decoder would fail on an unknown kind. The ID projection needs only the key.
        let raw = try openFixtureConnection(url)
        defer { sqlite3_close(raw) }
        try fixtureSQL(raw, "UPDATE clips SET kind = 'unknown' WHERE id = \(ids[80])")
        try expectError { _ = try store.entry(for: ids[80]) }
        try expectEqual(try store.selectionIDs(listID: manual), order)
    }

    private func testSearchSnapshots(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("search.sqlite"))
        let start = Date(timeIntervalSince1970: 1_750_000_000)
        let ids = try store.recordBatch((0..<260).map { index in
            plain("Snapshot sample \(index)", date: start.addingTimeInterval(Double(index)))
        })
        let manual = try store.createList(name: "Manual", sortMode: .manual)
        let smart = try store.createList(name: "Sample", rule: .init(matchMode: .all, conditions: [
            .pasteNowUniformType("public.text"), .pasteNowContainsText("SaMpLe")
        ]))
        let manualOrder = [ids[2], ids[0], ids[1]]
        let pinOrder = [ids[1], ids[2], ids[0]]
        try store.setMembership(true, entryIDs: manualOrder, listID: manual)
        try store.reorderMemberships(manualOrder, listID: manual)
        try store.setPinned(true, entryIDs: pinOrder)
        try store.reorderPinned(pinOrder)
        try store.rename(ids[1], title: "RÉSUMÉ")
        try store.setHiddenFromHistory(true, entryIDs: [ids[0]])
        // Span more than one TEMP copy batch, including both staged hides and deletions.
        _ = try store.stageDeletion([ids[1]] + Array(ids.dropFirst(4)), hidingCollectionMembers: true)

        let request = HistorySearchCancellation()
        let matches = try store.entries(search: "resume SAMPLE", searchScope: .titleAndBody,
                                        listID: smart, cancellation: request)
        try expectEqual(matches.map(\.id), [ids[1]])
        try expectEqual(try store.selectionIDs(search: "resume SAMPLE", searchScope: .titleAndBody,
                                              listID: smart, cancellation: request), matches.map(\.id))
        try expectEqual(matches.first?.isHiddenFromHistory, true)
        try expectEqual(try store.countEntries(search: "RESUME", searchScope: .titleAndBody,
                                               listID: smart, cancellation: request), 1)
        try expectEqual(try store.countEntries(search: "test writer", searchScope: .titleAndBody, cancellation: request), 0)
        try expectEqual(try store.countEntries(search: "test writer", cancellation: request), 4)
        try expectEqual(try store.entries(listID: manual, cancellation: request).map(\.id), manualOrder)
        try expectEqual(try store.entries(pinnedOnly: true, cancellation: request).map(\.id), pinOrder)
        try expectEqual(try store.entries(pinnedOnly: true, limit: 1, offset: 1, fromEnd: true,
                                          cancellation: request).map(\.id), [ids[2]])
        try expectEqual(try store.entries(search: "sample", pinnedOnly: true,
                                          cancellation: request).map(\.id), [ids[2], ids[1], ids[0]])
        try expectEqual(try store.entries(pinnedFirst: false, excludingHiddenFromHistory: true,
                                          cancellation: request).map(\.id), [ids[3], ids[2]])
        try expectEqual(try store.countEntries(listID: smart, excludingHiddenFromHistory: true, cancellation: request), 2)
        try expectEqual(try store.databasePage(listID: smart, cancellation: request).total, 4)
        try expectEqual(try store.entries(listID: Int64.max, cancellation: request).count, 0)
        try expect(try store.undoDeletion())
        try expectEqual(try store.countEntries(excludingHiddenFromHistory: true, cancellation: request), ids.count - 1)
        request.cancel()
        do {
            _ = try store.entries(search: "sample", cancellation: request)
            throw CheckFailure(reason: "a cancelled search returned a page")
        } catch is CancellationError {}

        #if DEBUG
        // Pause at an actual SQLite progress callback. The write must finish while the
        // scan is paused, and only the next query should see its newly committed clip.
        func checkWriteDuringScan(_ scan: (HistorySearchCancellation) throws -> Int) throws {
            let before = try store.countEntries(search: "sample")
            let draft = plain("Concurrent sample \(before)")
            // Post one event for the first progress callback. The callback consumes it.
            let first = DispatchSemaphore(value: 0)
            first.signal()
            let writer = DispatchGroup()
            let completedDuringScan = DispatchSemaphore(value: 0)
            let token = HistorySearchCancellation { _ in
                guard first.wait(timeout: .now()) == .success else { return }
                DispatchQueue.global().async(group: writer) { _ = try? store.record(draft) }
                if writer.wait(timeout: .now() + 5) == .success { completedDuringScan.signal() }
            }
            defer { writer.wait() }
            try expectEqual(try scan(token), before)
            try expect(completedDuringScan.wait(timeout: .now()) == .success)
            try expectEqual(try store.countEntries(search: "sample"), before + 1)
        }
        try checkWriteDuringScan { try store.entries(search: "sample", limit: 500, cancellation: $0).count }
        try checkWriteDuringScan { try store.countEntries(search: "sample", cancellation: $0) }
        let interrupt = HistorySearchCancellation { $0.cancel() }
        do {
            _ = try store.countEntries(search: "no matches", cancellation: interrupt)
            throw CheckFailure(reason: "an interrupted SQLite scan returned a count")
        } catch is CancellationError {}
        try expectEqual(try store.countEntries(search: "sample", cancellation: HistorySearchCancellation()), ids.count + 2)
        #endif
    }

    private func testSourceApplications(_ directory: URL) throws {
        let url = directory.appendingPathComponent("history.sqlite")
        let store = try HistoryStore(url: url)
        @discardableResult
        func record(_ text: String, _ bundle: String?, _ name: String?, at time: TimeInterval = 1) throws -> Int64 {
            try store.record(.init(kind: .text, title: text, text: text, sourceApp: name, sourceBundleID: bundle,
                                   payload: plain(text).payload, createdAt: Date(timeIntervalSince1970: time)))
        }

        let editor = "com.example.editor"
        try record("tie first", editor, "Previous", at: 2)
        try record("tie second", editor, "Shared Name", at: 2)
        try record("older but inserted later", editor, "Older")
        try record("empty name", editor, " \n\t", at: 3)
        try record("missing name", editor, nil, at: 4)
        let pending = try record("pending removal", editor, "Pending", at: 5)
        let hidden = try record("saved", "com.example.saved", "Shared Name")
        let unnamed = try record("no name available", "com.example.unknown", nil)
        try record("no bundle", nil, "Missing")
        try record("empty bundle", "", "Empty")
        try record("blank bundle", " \t", "Blank")
        let broken = try record("broken", "com.example.broken", "Broken")
        let raw = try openFixtureConnection(url)
        defer { sqlite3_close(raw) }
        try fixtureSQL(raw, "INSERT INTO quarantined_payloads VALUES (\(broken))")
        try store.setPinned(true, id: hidden)
        try store.setHiddenFromHistory(true, entryIDs: [hidden])
        let list = try store.createList(name: "Saved")
        try store.setMembership(true, entryID: unnamed, listID: list)
        let batch = try store.stageDeletion([pending, unnamed], hidingCollectionMembers: true)
        try expectEqual(batch.deletedIDs, [pending])
        try expectEqual(batch.hiddenIDs, [unnamed])

        let apps = try store.sourceApplications().sorted { $0.bundleID < $1.bundleID }
        try expectEqual(apps.map(\.bundleID), [editor, "com.example.saved", "com.example.unknown"])
        try expectEqual(apps.map(\.name), ["Shared Name", "Shared Name", nil])
        let cancelled = HistorySearchCancellation()
        cancelled.cancel()
        do {
            _ = try store.sourceApplications(cancellation: cancelled)
            throw CheckFailure(reason: "A cancelled source app query returned results")
        } catch is CancellationError {}
        try expect(try store.undoDeletion())
        let restored = try store.sourceApplications(cancellation: HistorySearchCancellation())
        try expectEqual(restored.first { $0.bundleID == editor }?.name, "Pending")
    }

    private func testDatabasePages(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let start = Date(timeIntervalSince1970: 1_750_000_000)
        // Number, timestamp and row ID must not all have the same order.
        let ids = try store.recordBatch((0..<112).map { number in
            plain("Record \(number)", date: start.addingTimeInterval(Double(number * 37 % 112)))
        })
        let first = try store.databasePage(sort: [.init(.text, ascending: true)], limit: 100)
        let last = try store.databasePage(sort: [.init(.text, ascending: true)], offset: 100, limit: 100)
        try expectEqual([first.total, first.offset, last.total, last.offset], [112, 0, 112, 100])
        try expectEqual((first.rows + last.rows).map(\.clip.id), ids)
        let descending = try store.databasePage(sort: [.init(.text, ascending: false)], offset: 100, limit: 4)
        try expectEqual(descending.rows.map(\.clip.id), [ids[11], ids[10], ids[9], ids[8]])
        let byLength = try store.databasePage(sort: [.init(.textLength, ascending: false),
                                                     .init(.text, ascending: true)], limit: 2)
        try expectEqual(byLength.rows.map(\.clip.id), [ids[100], ids[101]])
        try expectEqual(try store.databasePage(search: .exactID(ids[11])).rows.map(\.clip.id), [ids[11]])
        try expectEqual(try store.databasePage(search: .recordID("12")).total, 2)
        try expectEqual(try store.databasePage(search: .recordID("%")).total, 0)

        let manual = try store.createList(name: "Shelf 10", sortMode: .manual)
        let other = try store.createList(name: "Shelf 2")
        try store.createList(name: "Smart", rule: .init(search: "Record"))
        try store.setMembership(true, entryIDs: [ids[0], ids[1], ids[2]], listID: manual)
        try store.reorderMemberships([ids[0], ids[1], ids[2]], listID: manual)
        try store.setMembership(true, entryIDs: [ids[0], ids[111]], listID: other)
        try store.setPinned(true, entryIDs: [ids[0], ids[1]])
        try store.reorderPinned([ids[0], ids[1]])
        try store.setHiddenFromHistory(true, entryIDs: [ids[0]])
        try expectEqual(try store.databasePage(listID: manual).rows.map(\.clip.id), [ids[2], ids[1], ids[0]])
        try expectEqual(try store.databasePage(pinnedOnly: true).rows.map(\.clip.id), [ids[1], ids[0]])
        let pinned = try store.databasePage(listID: manual, pinnedOnly: true, pinnedListName: "Pinned",
                                            sort: [.init(.timestamp, ascending: true)])
        try expectEqual(pinned.rows.map(\.clip.id), [ids[0], ids[1]])
        let names = try unwrap(pinned.rows.first?.listNames)
        try expect(names.contains("Pinned") && names.contains("Shelf 10") && names.contains("Shelf 2"))
        try expect(!names.contains("Smart"))
        try store.setMembership(true, entryID: ids[11], listID: manual)
        let byList = try store.databasePage(search: .recordID("12"), sort: [.init(.list, ascending: true)])
        try expectEqual(byList.rows.map(\.clip.id), [ids[111], ids[11]])

        try store.stageDeletion([ids[0], ids[11]])
        try expectEqual(try store.databasePage().total, 110)
        try expectEqual(try store.databasePage(search: .exactID(ids[0])).total, 0)
        try expectEqual(try store.databasePage(listID: manual).rows.map(\.clip.id), [ids[2], ids[1]])
        try expect(try store.undoDeletion())
        try expectEqual(try store.databasePage(listID: manual).total, 4)
        let cancellation = HistorySearchCancellation()
        cancellation.cancel()
        do {
            _ = try store.databasePage(search: .text("Record"), sort: [.init(.text, ascending: true)],
                                       cancellation: cancellation)
            throw CheckFailure(reason: "a cancelled database query produced a page")
        } catch is CancellationError {}
        try expectEqual(try store.databasePage(limit: 1).rows.map(\.clip.id), [ids[3]])
    }

    private func testDatabaseText(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let prefix = String(repeating: "界👩‍🔬e\u{301}", count: 1_600)
        let earlier = Date(timeIntervalSince1970: 1_750_000_000)
        let short = prefix + " Café sample 2"
        let long = prefix + " Café sample 10"
        let two = try store.record(plain(short, date: earlier, source: "com.example.origin"))
        let ten = try store.record(plain(long, date: earlier.addingTimeInterval(1)))
        try store.rename(two, title: "Custom heading")
        let image = try store.record(.init(kind: .image, title: "Preview only", payload: .init(items: [
            .init(representations: [.init(type: "public.png", data: Data([1, 2, 3]))])
        ])))
        let empty = try unwrap(store.databasePage(search: .exactID(image)).rows.first)
        try expectEqual(empty.text, nil)
        try expectEqual(empty.textLength, 0)
        try expectEqual(try store.databasePage(search: .text("Custom heading")).total, 0)
        try expectEqual(try store.databasePage(search: .text("origin")).total, 0)
        try expectEqual(try store.databasePage(search: .content("heading origin")).rows.map(\.clip.id), [two])
        try expectEqual(try store.databasePage(search: .text("sample cafe")).total, 0)
        let page = try store.databasePage(search: .text("CAFE SAMPLE"), sort: [.init(.text, ascending: true)])
        try expectEqual(page.rows.map(\.clip.id), [two, ten])
        try expectEqual(page.rows.map(\.textLength), [short.count, long.count])
        let row = try unwrap(page.rows.first)
        try expectEqual(row.clip.title, "Custom heading")
        let preview = try unwrap(row.text)
        try expect(preview.hasPrefix("界👩‍🔬") && preview.count < short.count)
        let length = try store.databasePage(sort: [.init(.textLength, ascending: false)])
        try expectEqual(length.rows.map(\.clip.id), [ten, two, image])

        let body = "Original " + prefix + " résumé tail"
        let type = "public.utf8-plain-text"
        let item: [String: Any] = [
            "checksum": "database-import", "baseUniformType": type, "timestamp": 63.0, "text": body,
            "pasteItemDataStructArray": [["type": type, "data": Data("raw alternative".utf8).base64EncodedString()]]
        ]
        let archive: [String: Any] = ["items": [item], "lists": [], "applications": [], "excludeRules": []]
        let file = directory.appendingPathComponent("database-import.json")
        try JSONSerialization.data(withJSONObject: archive).write(to: file)
        try expectEqual(try store.importPasteNowExport(from: file), 1)
        let original = try unwrap(store.databasePage(search: .text("RESUME tail")).rows.first)
        try expectEqual(original.textLength, body.count)
        try expect(original.text?.hasPrefix("Original ") == true)
        try expectEqual(try store.databasePage(search: .text("raw alternative")).total, 0)

        let joined = short + "\nsecond item"
        let multiple = try store.record(ClipDraft(kind: .text, title: "Multiple", text: joined,
            payload: .init(items: plain(short).payload.items + plain("second item").payload.items)))
        let combined = try unwrap(store.databasePage(search: .text("sample 2\nsecond item")).rows.first)
        try expectEqual(combined.clip.id, multiple)
        try expectEqual(combined.textLength, joined.count)
        try expectEqual(try store.databaseRows(ids: [multiple, image, two]).map(\.clip.id), [multiple, image, two])
        try store.stageDeletion([multiple])
        try expectEqual(try store.databaseRows(ids: [multiple, image]).map(\.clip.id), [image])
        try store.undoDeletion()
    }

    private func testDatabasePhraseMatching(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let prefix = String(repeating: "x", count: 4_094)
        let phrase = try store.record(plain(prefix + "Ｃａｆｅ\u{301} Swift 👩‍🔬 Straße\r\nend%_"))
        let other = try store.record(plain("Swift CAFÉ"))
        let zero = try store.record(plain("before\0after"))
        func matches(_ query: String) throws -> [Int64] {
            try store.databasePage(search: .text(query), limit: 0).orderedIDs
        }
        // These cases follow the SQLite-backed Core Data predicate used for Text.
        for query in ["xCafe Swift", "café swift", "🔬", "strasse", "\nend%_"] {
            try expectEqual(try matches(query), [phrase])
        }
        try expectEqual(try matches("ＳＷＩＦＴ cafe"), [other])
        try expectEqual(try matches("cafe  swift"), [])
        try expectEqual(try matches("before\0suffix"), [zero])
        try expectEqual(try matches("\0before"), [])
        try expectEqual(try matches("after"), [])
        try expectEqual(try store.databasePage(search: .exactID(zero)).rows.first?.text, "before\0after")
    }

    private func testLongSearchBodyRecovery(_ directory: URL) throws {
        let url = directory.appendingPathComponent("legacy.sqlite")
        try Data().write(to: url)
        let fixture = try openFixtureConnection(url)
        try fixtureSQL(fixture, "PRAGMA encoding = 'UTF-16le'; CREATE TABLE seed(value INTEGER); DROP TABLE seed;")
        sqlite3_close(fixture)
        let body = String(repeating: "字", count: 48_000) + " RecoveredTail"
        let base = Date(timeIntervalSince1970: 1_750_000_000)
        let raw = try unwrap(body.data(using: .utf16))
        let payload = ClipboardPayload(items: [.init(representations: [.init(type: "public.utf16-plain-text", data: raw)])])
        let id: Int64 = try {
            let store = try HistoryStore(url: url)
            return try store.record(.init(kind: .text, title: "Legacy UTF-16", text: body, payload: payload, createdAt: base))
        }()
        let old = try openFixtureConnection(url)
        try fixtureSQL(old, "DROP TABLE clip_search_overflow; DROP TABLE clip_search_overflow_pending;")
        sqlite3_close(old)

        let store = try HistoryStore(url: url)
        let pendingArchive = directory.appendingPathComponent("pending.ocarchive")
        try store.exportArchive(to: pendingArchive)
        let destination = try HistoryStore(url: directory.appendingPathComponent("current.sqlite"))
        let unrelated = try destination.record(plain("Existing record"))
        try destination.importArchive(from: pendingArchive)
        try expectEqual(try store.countEntries(search: "recoveredtail", searchScope: .titleAndBody), 1)
        let recovered = try unwrap(destination.entries(search: "recoveredtail", searchScope: .titleAndBody).first)
        try expect(recovered.id != unrelated)
        try expectEqual(try store.entries(search: "recoveredtail", searchScope: .titleAndBody).map(\.id), [id])

        let replacement = try HistoryStore(url: directory.appendingPathComponent("replacement.sqlite"))
        _ = try replacement.record(.init(kind: .text, title: "Authoritative short body", text: "Current body only",
                                         payload: payload, createdAt: base.addingTimeInterval(1)))
        let replacementArchive = directory.appendingPathComponent("replacement.ocarchive")
        try replacement.exportArchive(to: replacementArchive)
        try destination.importArchive(from: replacementArchive)
        try expectEqual(try destination.entries(search: "recoveredtail", searchScope: .titleAndBody).count, 0)
        try expectEqual(try destination.entries(search: "Current body only", searchScope: .titleAndBody).map(\.id), [recovered.id])
    }

    private func testMissingRichTextSearchContent(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let body = "Searchable report details"
        let payload = ClipboardPayload(items: [.init(representations: [
            .init(type: "public.html", data: Data("<p>\(body)</p>".utf8))
        ])])
        let id = try store.record(.init(kind: .richText, title: "Rich Text", payload: payload))
        try store.rename(id, title: "My Report")
        try store.setPinned(true, id: id)
        let list = try store.createList(name: "Saved")
        try store.setMembership(true, entryIDs: [id], listID: list)
        try expectEqual(try store.entries(search: "searchable details").count, 0)

        let reacquired = ClipDraft(kind: .richText, title: body, text: body, sourceApp: "Browser", payload: payload)
        try expectEqual(try store.record(reacquired), id)
        let found = try unwrap(store.entries(search: "details Browser").first)
        try expectEqual(found.id, id)
        try expectEqual(found.title, "My Report")
        try expectEqual(found.text, body)
        try expect(found.isPinned)
        try expectEqual(try store.entries(listID: list).map(\.id), [id])
        try expectEqual(try store.payload(for: id), payload)

        let changedMetadata = ClipDraft(kind: .richText, title: body, text: "replacement", payload: payload)
        try expectEqual(try store.record(changedMetadata), id)
        try expectEqual(try store.entries(search: "replacement").count, 0)
        try expectEqual(try store.entry(for: id)?.text, body)
    }

    private func testGroupedLinkIndexes(_ directory: URL) throws {
        let url = directory.appendingPathComponent("links.sqlite")
        let store = try HistoryStore(url: url)
        let first = "https://example.invalid/first"
        let second = "https://example.invalid/secondary-bookmark"
        let longTitle = String(repeating: "a", count: 4_200)
        let full = "First\n\(first)\n\(longTitle)\n\(second)"
        let data = try PropertyListSerialization.data(fromPropertyList: [[first, second], ["First", longTitle]],
                                                       format: .binary, options: 0)
        let payload = ClipboardPayload(items: [.init(representations: [
            .init(type: "WebURLsWithTitlesPboardType", data: data)
        ])])
        let id = try store.record(.init(kind: .link, title: "First", text: first, payload: payload))
        try store.rename(id, title: "Saved bookmarks")
        try store.setPinned(true, id: id)
        let list = try store.createList(name: "Saved")
        try store.setMembership(true, entryID: id, listID: list)
        let smart = try store.createList(name: "Bookmarks", rule: .init(matchMode: .all, conditions: [
            .pasteNowUniformType("public.url"), .pasteNowContainsText("secondary-bookmark")
        ]))
        let fixture = try openFixtureConnection(url)
        defer { sqlite3_close(fixture) }
        try fixtureSQL(fixture, "INSERT INTO clip_search_overflow VALUES (\(id), 0, 'staleoverflow')")
        try expectEqual(try store.entries(search: "staleoverflow").map(\.id), [id])
        try expectEqual(try store.entries(listID: smart), [])
        let parser: @Sendable (ClipboardPayload) -> String? = { $0 == payload ? full : nil }
        store.setGroupedLinkTextProvider(parser)
        let recopy = ClipDraft(kind: .link, title: "First", text: full, sourceApp: "Browser", payload: payload)
        try expectEqual(try store.recordCaptured([recopy]), [id])
        let row = try unwrap(store.entries(search: "secondary-bookmark", searchScope: .titleAndBody, listID: list).first)
        try expectEqual(row.id, id)
        try expectEqual(row.title, "Saved bookmarks")
        try expect(row.hasCustomTitle && row.isPinned)
        try expectEqual(row.text, String(full.prefix(4_096)))
        try expectEqual(try store.entries(search: "staleoverflow"), [])
        try expectEqual(try store.entries(listID: smart).map(\.id), [id])
        try expectEqual(try store.payload(for: id), payload)
        try expect(!(try store.maintainGroupedLinkIndexes()))

        let archive = directory.appendingPathComponent("links.ocarchive")
        try store.exportArchive(to: archive)
        let copy = try HistoryStore(url: directory.appendingPathComponent("copy.sqlite"))
        copy.setGroupedLinkTextProvider(parser)
        try expect(!(try copy.maintainGroupedLinkIndexes()))
        try copy.importArchive(from: archive)
        let restoredSmart = try unwrap(copy.lists().first { $0.name == "Bookmarks" })
        try expectEqual(try copy.entries(listID: restoredSmart.id).map(\.title), ["Saved bookmarks"])

        let legacyURL = directory.appendingPathComponent("legacy.sqlite")
        let legacy = try HistoryStore(url: legacyURL)
        func legacyDraft(_ key: String) -> ClipDraft {
            .init(kind: .link, title: first, text: first, payload: .init(items: [.init(representations: [
                .init(type: "fixture.bookmarks", data: Data(key.utf8))
            ])]))
        }
        let ids = try legacy.recordBatch((0..<65).map { legacyDraft(String($0)) })
        let imported = try legacy.record(legacyDraft("imported"))
        let large = legacyDraft(String(repeating: "x", count: 131_072))
        let largeID = try legacy.record(large)
        let raw = try openFixtureConnection(legacyURL)
        defer { sqlite3_close(raw) }
        try fixtureSQL(raw, """
            UPDATE clip_pastenow_fields SET body_mode = 1, imported = 1 WHERE clip_id = \(imported);
            UPDATE clip_pastenow_types SET primary_type = 'public.text', imported = 1 WHERE clip_id = \(imported);
            """)
        let shortText = first + "\n" + second
        let validGroup: @Sendable (ClipboardPayload) -> String? = { _ in shortText }
        try expect(!(try legacy.maintainGroupedLinkIndexes()))
        legacy.setGroupedLinkTextProvider(validGroup)
        try expect(try legacy.maintainGroupedLinkIndexes())
        try expectEqual(try legacy.entry(for: ids[64])?.text, shortText)
        try expectEqual(try legacy.entry(for: ids[0])?.text, first)
        let reopened = try HistoryStore(url: legacyURL)
        reopened.setGroupedLinkTextProvider(validGroup)
        try expect(try reopened.maintainGroupedLinkIndexes())
        try expect(!(try reopened.maintainGroupedLinkIndexes()))
        try expectEqual(try reopened.countEntries(search: "secondary-bookmark", pasteNowUniformType: "public.url"), ids.count)
        try expectEqual(try reopened.entry(for: largeID)?.text, first)
        try expectEqual(try reopened.record(large), largeID)
        try expectEqual(try reopened.entry(for: largeID)?.text, shortText)
        try expectEqual(try reopened.record(legacyDraft("imported")), imported)
        try expectEqual(try reopened.entries(pasteNowUniformType: "public.text").map(\.id), [imported])
        try expectEqual(try reopened.entry(for: imported)?.text, first)
        let fresh = try reopened.record(legacyDraft("new"))
        try expectEqual(try reopened.entry(for: fresh)?.text, shortText)
        try expectEqual(try reopened.countEntries(search: "secondary-bookmark", pasteNowUniformType: "public.url"), ids.count + 2)
    }

    private func testLinkGroupUpgrade(_ directory: URL) throws {
        let url = directory.appendingPathComponent("links.sqlite")
        let store = try HistoryStore(url: url)
        let first = "https://example.invalid/first"
        let second = "https://example.invalid/Second-Bookmark"
        let last = "https://example.invalid/Final-Address"
        let label = String(repeating: "画", count: 1_500)
        let web = try PropertyListSerialization.data(fromPropertyList: [[first, second], ["One", label]],
                                                      format: .binary, options: 0)
        let bookmark = ClipboardRepresentation(type: "WebURLsWithTitlesPboardType", data: web)
        let primary = ClipboardRepresentation(type: "public.url", data: Data(first.utf8))
        let icon = ClipboardRepresentation(type: "public.png", data: Data(repeating: 7, count: 1_100_000))
        let lastURL = ClipboardRepresentation(type: "public.url", data: Data(last.utf8))
        let lastName = ClipboardRepresentation(type: "public.url-name", data: Data("Last".utf8))
        let lastDescription = ClipboardRepresentation(type: "public.utf8-plain-text", data: Data("Notes".utf8))
        let firstItem = ClipboardItem(representations: [primary, bookmark, icon])
        let payload = ClipboardPayload(items: [firstItem, .init(representations: [lastURL, lastName, lastDescription])])
        let old = ClipDraft(kind: .link, title: "Batch", text: "Previous-index-only", payload: payload)
        let id = try store.record(old)
        let raw = try openFixtureConnection(url)
        defer { sqlite3_close(raw) }
        try fixtureSQL(raw, "CREATE TABLE grouped_link_progress AS SELECT 0 AS next_id")
        let group = "One\n\(first)\n\(label)\n\(second)"
        let combined = group + "\nLast\nNotes\n" + last
        let parser: @Sendable (ClipboardPayload) -> String? = { value in
            guard let formats = value.items.first?.representations, formats.contains(bookmark) else { return nil }
            if value.items.count == 1 { return group }
            guard value.items.count == 2, value.items[1].representations == [lastURL, lastName, lastDescription] else {
                return nil
            }
            return combined
        }
        store.setGroupedLinkTextProvider { value in
            // The upgrade must project the original references, skipping the large icon.
            guard value.items.first?.representations == [primary, bookmark] else { return nil }
            return parser(value)
        }
        try expect(try store.maintainGroupedLinkIndexes())
        let indexed = try unwrap(store.entries(search: "Second-Bookmark final-address").first)
        try expectEqual(indexed.id, id)
        try expectEqual(try store.entries(search: "previous-index-only").map(\.id), [id])
        try expect(try store.searchContext(for: indexed, term: "final-address")?.contains("Final-Address") == true)
        try expectEqual(try store.payload(for: id), payload)
        let reopened = try HistoryStore(url: url)
        reopened.setGroupedLinkTextProvider { _ in "Unexpected second pass" }
        try expect(!(try reopened.maintainGroupedLinkIndexes()))
        try expectEqual(try reopened.entries(search: "Unexpected"), [])
        reopened.setGroupedLinkTextProvider(parser)
        try expectEqual(try reopened.record(old), id)
        try expectEqual(try reopened.entries(search: "previous-index-only final-address").map(\.id), [id])

        // A JSON import after that cursor has finished must retain its native
        // text subject, even when the subject is a short excerpt.
        let source = directory.appendingPathComponent("links.json")
        let caption = "Imported-original-subject"
        let item: [String: Any] = [
            "checksum": "bookmarks", "baseUniformType": "public.url", "secondaryUniformType": "public.text",
            "timestamp": 42.0, "text": caption,
            "pasteItemDataStructArray": firstItem.representations.map { ["type": $0.type, "data": $0.data.base64EncodedString()] }
        ]
        let json: [String: Any] = ["items": [item], "lists": [], "applications": [], "excludeRules": []]
        try JSONSerialization.data(withJSONObject: json).write(to: source)
        try expectEqual(try reopened.importPasteNowExport(from: source), 1)
        try expectEqual(try reopened.importPasteNowExport(from: source), 1)
        let imported = try unwrap(reopened.entries(search: "imported-original-subject second-bookmark").first)
        try expectEqual(imported.text, caption)
        try expectEqual(imported.kind, .link)
        try expectEqual(try reopened.payload(for: imported.id), ClipboardPayload(items: [firstItem]))
        let matchesNative = try reopened.createList(name: "Original", rule: .init(matchMode: .all, conditions: [
            .pasteNowContainsText(caption), .pasteNowUniformType("public.text")
        ]))
        let bookmarkList = try reopened.createList(name: "Bookmark", rule: .init(matchMode: .all, conditions: [
            .pasteNowContainsText("Second-Bookmark")
        ]))
        try expectEqual(try reopened.entries(listID: matchesNative).map(\.id), [imported.id])
        try expectEqual(try reopened.entries(listID: bookmarkList).map(\.id), [id])
        reopened.setGroupedLinkTextProvider { value in
            guard value.items.first?.representations == [primary, bookmark] else { return nil }
            return parser(value)
        }
        try expect(try reopened.searchContext(for: imported, term: "second-bookmark")?.contains("Second-Bookmark") == true)
        let archive = directory.appendingPathComponent("links.ocarchive")
        try reopened.exportArchive(to: archive)
        let restored = try HistoryStore(url: directory.appendingPathComponent("restored.sqlite"))
        restored.setGroupedLinkTextProvider(parser)
        try restored.importArchive(from: archive)
        try expectEqual(try restored.countEntries(search: "Second-Bookmark"), 2)
        try expectEqual(try restored.entries(search: "imported-original-subject second-bookmark").first?.text, caption)
        try expect(!(try restored.maintainGroupedLinkIndexes()))
    }

    private func testRichSearchContentFromArchive(_ directory: URL) throws {
        let body = "Recovered document body"
        let payload = ClipboardPayload(items: [.init(representations: [
            .init(type: "public.html", data: Data("<p>\(body)</p>".utf8))
        ])])
        let recent = Date(timeIntervalSince1970: 1_750_000_000)
        let earlier = recent.addingTimeInterval(-60)
        for archiveIsNewer in [true, false] {
            let root = directory.appendingPathComponent(archiveIsNewer ? "newer" : "older")
            try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
            let store = try HistoryStore(url: root.appendingPathComponent("local.sqlite"))
            let incoming = try HistoryStore(url: root.appendingPathComponent("remote.sqlite"))
            let archive = root.appendingPathComponent("history.ocarchive")
            let id = try store.record(.init(kind: .richText, title: "Local", text: archiveIsNewer ? body : nil,
                                            sourceApp: "Editor", payload: payload, createdAt: archiveIsNewer ? earlier : recent))
            try store.rename(id, title: "My Document")
            try store.setPinned(true, id: id)
            _ = try incoming.record(.init(kind: .richText, title: "Remote", text: archiveIsNewer ? nil : body,
                                          sourceApp: "Browser", payload: payload, createdAt: archiveIsNewer ? recent : earlier))
            try incoming.exportArchive(to: archive)
            try store.importArchive(from: archive)

            let entry = try unwrap(store.entries(search: "document body").first)
            try expectEqual(entry.id, id)
            try expectEqual(entry.text, body)
            try expectEqual(entry.title, "My Document")
            try expectEqual(entry.createdAt, recent)
            try expectEqual(entry.sourceApp, archiveIsNewer ? "Browser" : "Editor")
            try expect(entry.isPinned)
            try expectEqual(try store.payload(for: id), payload)
        }
    }

    private func testOriginalDataExport(_ directory: URL) throws {
        let database = directory.appendingPathComponent("history.sqlite")
        let destination = directory.appendingPathComponent("clipboard.json")
        let store = try HistoryStore(url: database)
        let large = Data((0..<98_309).map { UInt8(truncatingIfNeeded: $0) })
        let representations: [ClipboardRepresentation] = [
            .init(type: "public.rtf", data: large),
            .init(type: "public.utf8-plain-text", data: Data("fixture café".utf8)),
            .init(type: "fixture.type\"\n", data: Data())
        ]
        let fileRepresentation = ClipboardRepresentation(type: "public.file-url",
                                                          data: Data("file:///fixture/does-not-exist.pdf".utf8))
        let item = ClipboardItem(representations: representations)
        let single = try store.record(.init(kind: .richText, title: "Fixture", payload: .init(items: [item])))
        let grouped = try store.record(.init(kind: .file, title: "Fixture group",
                                             payload: .init(items: [item, .init(representations: [fileRepresentation])])))

        try expect(try store.exportOriginalData(for: single, to: destination))
        let decoder = JSONDecoder()
        let json = try Data(contentsOf: destination)
        try expectEqual(try decoder.decode([ClipboardRepresentation].self, from: json), representations)
        let attributes = try FileManager.default.attributesOfItem(atPath: destination.path)
        try expectEqual((attributes[.posixPermissions] as? NSNumber)?.intValue, 0o600)
        try expect(try !store.exportOriginalData(for: -1, to: destination))
        try expectEqual(try Data(contentsOf: destination), json)

        try expect(try store.exportOriginalData(for: grouped, to: destination))
        let groupedJSON = try Data(contentsOf: destination)
        try expectEqual(try decoder.decode([[ClipboardRepresentation]].self, from: groupedJSON),
                        [representations, [fileRepresentation]])
        try expectError { _ = try store.exportOriginalData(for: single, to: database) }
        let journal = URL(fileURLWithPath: database.path + "-wal")
        try expectError { _ = try store.exportOriginalData(for: single, to: journal) }
        try expectEqual(try store.entry(for: single)?.id, single)
        let names = try FileManager.default.contentsOfDirectory(atPath: directory.path)
        try expect(!names.contains(where: { $0.hasPrefix(".clipboard-") }))
    }

    private func testUnreadablePayloads(_ directory: URL) throws {
        let url = directory.appendingPathComponent("history.sqlite")
        let archive = directory.appendingPathComponent("history.ocarchive")
        let store = try HistoryStore(url: url)
        let affected = try store.record(plain("Corrupt fixture"))
        let healthy = try store.record(plain("Healthy fixture"))
        let raw: OpaquePointer? = try openFixtureConnection(url)
        defer { sqlite3_close(raw) }
        try fixtureSQL(raw, "UPDATE clip_payloads SET data = X'000102' WHERE clip_id = \(affected)")
        try expect(!(try store.editText("Conflict", id: affected, ifUnchanged: plain("Corrupt fixture").payload)))
        do {
            _ = try store.payload(for: affected)
            throw CheckFailure(reason: "Unreadable payload was returned as a normal clip")
        } catch HistoryStoreError.unreadablePayload {
            // Isolation occurs on access.
        }
        try expectEqual(try store.entries().map(\.id), [healthy])
        try expect(try store.payload(for: affected) == nil)
        try expect(!(try store.editText("Quarantined", id: affected)))

        var statement: OpaquePointer?
        guard sqlite3_prepare_v2(raw, "SELECT hex(data) FROM clip_payloads WHERE clip_id = \(affected)", -1, &statement, nil) == SQLITE_OK
        else { throw CheckFailure(reason: "Could not read preserved raw fixture") }
        defer { sqlite3_finalize(statement) }
        guard sqlite3_step(statement) == SQLITE_ROW, let bytes = sqlite3_column_text(statement, 0) else {
            throw CheckFailure(reason: "Original unreadable data was not preserved")
        }
        try expectEqual(String(cString: bytes), "000102")
        sqlite3_reset(statement)

        let unseen = try store.record(plain("Unreadable on first export"))
        try fixtureSQL(raw, "UPDATE clip_payloads SET data = X'000304' WHERE clip_id = \(unseen)")
        try expectEqual(try store.exportArchive(to: archive), 1)
        try expect(try store.entry(for: unseen) == nil)
        let imported = try HistoryStore(url: directory.appendingPathComponent("incoming.sqlite"))
        try imported.importArchive(from: archive)
        try expectEqual(try imported.entries().map(\.title), ["Healthy fixture"])
        let recopied = try store.record(plain("Corrupt fixture"))
        try expect(recopied != affected)
        try expect(try store.entry(for: recopied) != nil)

        // Reproduce an edit between the snapshot and the quarantine write.
        // Both versions have the same ID and encoded length.
        let repaired = try store.record(plain("Repaired fixture"))
        let size = try unwrap(store.entry(for: repaired)).byteCount
        try fixtureSQL(raw, "UPDATE clip_payloads SET data = zeroblob(\(size)) WHERE clip_id = \(repaired)")
        try expect(try store.payload(for: repaired, maximumEncodedBytes: size) == nil)
        try expect(try store.editText("Repaired fixture", id: repaired))
        try expectEqual(try store.entry(for: repaired)?.byteCount, size)
        try expect(!(try store.quarantinePayload(id: repaired, ifUnchanged: Data(count: size))))
        try expect(!(try store.quarantinePayload(id: repaired, ifUnchanged: nil)))
        try expectEqual(try store.payload(for: repaired), plain("Repaired fixture").payload)

        try fixtureSQL(raw, "DELETE FROM clip_payloads WHERE clip_id = \(repaired)")
        do {
            _ = try store.payload(for: repaired)
            throw CheckFailure(reason: "Missing payload was not quarantined")
        } catch HistoryStoreError.unreadablePayload {}
        try expect(try store.entry(for: repaired) == nil)
    }

    private func testHistoryLocationRecovery(_ directory: URL) throws {
        let original = try HistoryLocation.activeURL(in: directory)
        let originalBytes = Data("unreadable SQLite fixture".utf8)
        try originalBytes.write(to: original)
        do {
            _ = try HistoryStore(url: original)
            throw CheckFailure(reason: "An unreadable database did not fail to open")
        } catch let error as HistoryStoreError where error.indicatesDatabaseCorruption {
            // Recovery needs the user's explicit choice here.
        }
        let recovered = try HistoryLocation.startFresh(in: directory)
        try expect((try HistoryLocation.activeURL(in: directory)) != original)
        try expectEqual(try Data(contentsOf: original), originalBytes)
        _ = try recovered.record(plain("New history"))
        let new = try HistoryStore(url: HistoryLocation.activeURL(in: directory))
        try expectEqual(try new.entries().map(\.title), ["New history"])
    }

    private func testLinkTitleUpdates(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let address = "https://example.com/handbook"
        let draft = ClipDraft(kind: .link, title: address, text: address, payload: plain(address).payload)
        let id = try store.record(draft)
        try expect(try store.updateLinkTitle("Example Handbook", id: id, ifTitleIs: address, capturedAt: draft.createdAt))
        try expectEqual(try store.entries(search: "example handbook path").count, 0)
        try expectEqual(try store.entries(search: "Example Handbook").first?.id, id)
        try expectEqual(try store.entries(search: "example.com/handbook").first?.id, id)
        try expectEqual(try store.payload(for: id), draft.payload)
        try expect(!(try store.updateLinkTitle("Outdated", id: id, ifTitleIs: address, capturedAt: draft.createdAt)))
        let repeated = ClipDraft(kind: .link, title: address, text: address, payload: draft.payload,
                                 createdAt: draft.createdAt.addingTimeInterval(1))
        try expectEqual(try store.record(repeated), id)
        try expectEqual(try store.entry(for: id)?.title, "Example Handbook")
        let recordedDate = try unwrap(store.entry(for: id)?.createdAt)
        try expect(abs(recordedDate.timeIntervalSince(repeated.createdAt)) < 0.000_001)
        try store.rename(id, title: "Manual title")
        try expect(!(try store.updateLinkTitle("Override", id: id, ifTitleIs: "Manual title", capturedAt: repeated.createdAt)))
        try expectEqual(try store.entry(for: id)?.title, "Manual title")
        let second = ClipDraft(kind: .link, title: address + "?2", text: address, payload: plain(address + "?2").payload)
        let secondID = try store.record(second)
        try expect(!(try store.updateLinkTitle("Old capture", id: secondID, ifTitleIs: second.title,
                                               capturedAt: second.createdAt.addingTimeInterval(-1))))
    }

    private func openFixtureConnection(_ url: URL) throws -> OpaquePointer? {
        var handle: OpaquePointer?
        guard sqlite3_open_v2(url.path, &handle, SQLITE_OPEN_READWRITE, nil) == SQLITE_OK else {
            sqlite3_close(handle)
            throw CheckFailure(reason: "Could not access temporary SQLite fixture")
        }
        return handle
    }

    private func fixtureSQL(_ handle: OpaquePointer?, _ statement: String) throws {
        guard sqlite3_exec(handle, statement, nil, nil, nil) == SQLITE_OK else {
            throw CheckFailure(reason: "Could not update temporary SQLite fixture")
        }
    }

    private func testExactPayloadAndDuplicatePersistAcrossConnections(_ directory: URL) throws {
        let url = directory.appendingPathComponent("history.sqlite")
        let original = Date.now.addingTimeInterval(-60)
        let payload = ClipboardPayload(items: [
            .init(representations: [
                .init(type: "public.rtf", data: Data([0xff, 0x22, 0x00, 0xf1])),
                .init(type: "public.utf8-plain-text", data: Data("café\u{0}剪贴板".utf8)),
                .init(type: "com.example.empty", data: Data())
            ]),
            .init(representations: [.init(type: "public.file-url", data: Data("file:///tmp/sample%20file".utf8))])
        ])
        let store = try HistoryStore(url: url)
        let identifier = try store.record(.init(kind: .richText, title: "Café", text: "café\u{0}剪贴板", payload: payload, createdAt: original))
        try expectEqual(try store.entry(for: identifier)?.hasCustomTitle, false)
        let group = try store.createList(name: "Saved")
        let companion = try store.record(plain("Another saved clip"))
        try store.setMembership(true, entryIDs: [identifier, companion], listID: group)
        try store.reorderMemberships([identifier, companion], listID: group)
        try store.reorderMemberships([companion, identifier], listID: group)
        try expectEqual(try store.record(.init(kind: .richText, title: "Title from a later copy",
                                              text: "Later preview text", sourceApp: "Editor", payload: payload)), identifier)
        try expectEqual(try store.entry(for: identifier)?.title, "Café")
        try expectEqual(try store.entry(for: identifier)?.text, "café\u{0}剪贴板")
        try expectEqual(try store.entries(search: "café editor").first?.id, identifier)
        try expectEqual(try store.entries(search: "Later preview text").count, 0)
        try expectEqual(try store.entries(listID: group).map(\.id), [companion, identifier])
        try store.setPinned(true, id: identifier)
        try store.rename(identifier, title: "My clipping")
        let second = try HistoryStore(url: url)
        let duplicate = try second.record(.init(kind: .richText, title: "Another name", text: "café\u{0}剪贴板", sourceApp: "Notes", payload: payload))
        try expectEqual(identifier, duplicate)
        try expectEqual(try second.payload(for: duplicate), payload)
        let results = try store.entries(search: "CAFE 剪贴板 Notes")
        try expectEqual(results.count, 1)
        try expectEqual(results.first?.title, "My clipping")
        try expectEqual(results.first?.hasCustomTitle, true)
        try expectEqual(results.first?.isPinned, true)
        try expect((results.first?.createdAt ?? .distantPast) > original)
        try expectEqual(try second.entries(listID: group).map(\.id), [companion, identifier])
    }

    private func testPlainTextRepeats(_ directory: URL) throws {
        let url = directory.appendingPathComponent("history.sqlite")
        let text = String(repeating: "common prefix ", count: 12) + "剪贴板"
        let alternateType = "public.utf16-external-plain-text"
        let primary = ClipboardRepresentation(type: "public.utf8-plain-text", data: Data(text.utf8))
        let alternate = ClipboardRepresentation(type: alternateType, data: try unwrap(text.data(using: .utf16)))
        let nativeEncoding: String.Encoding = UInt16(littleEndian: 1) == 1 ? .utf16LittleEndian : .utf16BigEndian
        let native = ClipboardRepresentation(type: "public.utf16-plain-text", data: try unwrap(text.data(using: nativeEncoding)))
        let marker = ClipboardRepresentation(type: "org.nspasteboard.ConcealedType", data: Data())
        func draft(_ representations: [ClipboardRepresentation], kind: ClipKind = .text,
                   notes: String = text) -> ClipDraft {
            .init(kind: kind, title: notes, text: notes,
                  payload: .init(items: [.init(representations: representations)]))
        }

        let original = try HistoryStore(url: url)
        let id = try original.record(draft([primary]))
        let store = try HistoryStore(url: url)
        try expectEqual(try store.record(draft([primary, alternate])), id)
        try expectEqual(try store.record(draft([primary, native])), id)
        try expectEqual(try store.payload(for: id), draft([primary]).payload)

        let conflicting = ClipboardRepresentation(type: alternateType, data: try unwrap((text + " changes").data(using: .utf16)))
        let differentAlternate = try store.record(draft([primary, conflicting]))
        try expect(differentAlternate != id)
        let rich = ClipboardRepresentation(type: "public.rtf", data: Data("{\\rtf1 formatted}".utf8))
        try expect(try store.record(draft([primary, rich], kind: .richText)) != id)
        try expect(try store.record(draft([alternate, primary])) != id)
        let different = text + " extension"
        try expect(try store.record(plain(different)) != id)

        let concealed = try store.record(draft([primary, marker]))
        try expect(concealed != id)
        try expectEqual(try store.record(draft([primary, alternate, marker])), concealed)
        try expectEqual(try store.payload(for: concealed), draft([primary, marker]).payload)
        try expectEqual(try store.record(draft([primary, alternate])), id)
        try expectEqual(try store.entries().count, 6)
    }

    private func testCaptureBatch(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let now = Date.now
        let oldest = plain("first", date: now.addingTimeInterval(-2))
        let invalid = ClipDraft(kind: .text, title: "Invalid", payload: ClipboardPayload(items: []))
        try expectError { _ = try store.recordBatch([oldest, invalid]) }
        try expect(try store.entries().isEmpty)
        let middle = plain("second", date: now.addingTimeInterval(-1))
        let latest = plain("third", date: now)
        let identifiers = try store.recordBatch([oldest, latest, middle])
        try expectEqual(identifiers.count, 3)
        try expectEqual(try store.entries().map(\.id), [identifiers[1], identifiers[2], identifiers[0]])
        try expectEqual(try store.recordBatch([plain("second")]), [identifiers[2]])
    }

    private func testDroppedBatch(_ directory: URL) throws {
        let url = directory.appendingPathComponent("history.sqlite")
        let store = try HistoryStore(url: url)
        let list = try store.createList(name: "Drop target")
        let now = Date(timeIntervalSince1970: 10_000)
        func draft(_ label: String) -> ClipDraft { plain(label, date: now) }
        func checkOrder(_ titles: [String], mode: ClipListSortMode = .manual) throws {
            try expectEqual(try store.entries(listID: list).map(\.title), titles)
            try expectEqual(try store.entries(pinnedOnly: true).map(\.title), titles)
            try expectEqual(try store.lists().first?.sortMode, mode)
            try expectEqual(try store.pinnedSortMode(), mode)
        }
        let initial = try store.recordDropped(["A", "B", "C"].map(draft), listID: list, pinned: true)
        try expectEqual(try store.entries().map(\.id), initial)
        try checkOrder(["A", "B", "C"], mode: .byTime)

        // A neighboring clip can be missing, already a member of the batch, or both.
        let inserted = try store.recordDropped([draft("P"), draft("B"), draft("Q"), draft("P")],
                                               listID: list, pinned: true,
                                               before: [Int64.max, initial[1], initial[2]], after: [initial[2]])
        try expectEqual(inserted.count, 4)
        try expectEqual(inserted[0], inserted[3])
        try expectEqual(inserted[1], initial[1])
        try checkOrder(["A", "P", "B", "Q", "C"])

        // With no valid row, prepend only the new members, in the original drag order.
        try store.recordDropped(["D", "E", "P", "D"].map(draft), listID: list, pinned: true)
        try checkOrder(["D", "E", "A", "P", "B", "Q", "C"])
        try store.recordDropped([draft("A"), draft("Q")], listID: list, pinned: true,
                                before: [Int64.max, inserted[2]], after: [inserted[2], Int64.max, initial[2]])
        try checkOrder(["D", "E", "P", "B", "C", "A", "Q"])
        func move(_ ids: [Int64], before: Int64?, after: Int64?) throws {
            try store.positionMemberships(ids, before: before, after: after, listID: list)
            try store.positionPinned(ids, before: before, after: after)
        }
        // Use only the two visible neighbors. The rest of the list can be off page.
        try move([inserted[0], initial[0]], before: initial[1], after: nil)
        try checkOrder(["D", "E", "P", "A", "B", "C", "Q"])
        try move([initial[1], inserted[2]], before: Int64.max, after: inserted[0])
        let expected = ["D", "E", "P", "B", "Q", "A", "C"]
        try checkOrder(expected)
        try move([initial[0], Int64.max], before: inserted[0], after: nil)
        try move([initial[0], initial[0]], before: initial[1], after: nil)
        try checkOrder(expected)

        let smart = try store.createList(name: "Smart", rule: .init(search: "new"))
        try expectError { try store.recordDropped([draft("new smart")], listID: smart) }
        try expectError { try store.recordDropped([draft("new expired")], listID: Int64.max) }
        let raw = try openFixtureConnection(url)
        defer { sqlite3_close(raw) }
        try fixtureSQL(raw, """
            CREATE TRIGGER fail_position BEFORE UPDATE OF position ON pinned_order
            BEGIN SELECT RAISE(ABORT, 'Test failure while arranging pins'); END
            """)
        try expectError {
            try store.recordDropped([draft("new one"), draft("new two")], listID: list, pinned: true,
                                    before: [initial[0]])
        }
        try expect(try store.entries(search: "new").isEmpty)
        try checkOrder(expected)
    }

    private func testCapturedListMembership(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let list = try store.createList(name: "Notes", sortMode: .manual)
        let existing = plain("Already in history")
        let existingID = try store.record(existing)
        let note = plain("A new note")
        let noteID = try unwrap(store.recordCaptured([note], listID: list).first)
        try expectEqual(try store.entries(listID: list).map(\.id), [noteID])
        try expectEqual(try store.usageStatistics(), HistoryUsageStatistics(newClips: 1))

        let repeated = try store.recordCaptured([existing, note, existing], listID: list)
        try expectEqual(repeated, [existingID, noteID, existingID])
        try expectEqual(try store.entries(listID: list).map(\.id), [existingID, noteID])
        try expectEqual(try store.usageStatistics(), HistoryUsageStatistics(newClips: 1))

        let deleted = try store.createList(name: "Removed while editing")
        try store.deleteList(deleted)
        try store.setHiddenFromHistory(true, entryIDs: [noteID])
        do {
            try store.recordCaptured([note, plain("Uncommitted note")], listID: deleted)
            throw CheckFailure(reason: "Saving to a deleted list should fail")
        } catch HistoryStoreError.invalidManualList {}
        try expect(try store.entries(search: "Uncommitted note").isEmpty)
        try expectEqual(try store.entry(for: noteID)?.isHiddenFromHistory, true)
        try expectEqual(try store.entries(listID: list).map(\.id), [existingID, noteID])
        try expectEqual(try store.usageStatistics(), HistoryUsageStatistics(newClips: 1))
    }

    private func testCapturedExclusionTypes(_ directory: URL) throws {
        let url = directory.appendingPathComponent("history.sqlite")
        let store = try HistoryStore(url: url)
        let original = plain("first")
        let image = ClipDraft(kind: .image, title: "Picture", payload: .init(items: [
            .init(representations: [.init(type: "public.png", data: Data([1, 2, 3]))])
        ]))
        let names = ["com.example.private-source", "Custom Pasteboard Type", "com.example.第三"]
        let candidates = ["", "   ", "type\nmore", "bad\0name", String(repeating: "é", count: 513), names[0]]
            + names + ["com.example.fourth"]
        let ids = try store.recordCaptured([original, image, plain("last")], exclusionTypes: candidates)
        try expectEqual(ids.count, 3)
        let reopened = try HistoryStore(url: url)
        for id in ids { try expectEqual(try reopened.exclusionTypes(for: id), names) }
        try expectEqual(try reopened.payload(for: ids[0]), original.payload)
        try expectEqual(try reopened.payload(for: ids[1]), image.payload)
        try expect(try reopened.entries(search: names[0]).isEmpty)
        try expect(try reopened.entries(pasteNowUniformType: names[0]).isEmpty)
        try reopened.rename(ids[0], title: "Custom title")
        try expectEqual(try store.exclusionTypes(for: ids[0]), names)

        let replacement = ["com.example.replacement"]
        let invalid = ClipDraft(kind: .text, title: "Invalid", payload: .init(items: []))
        try expectError { _ = try store.recordCaptured([original, invalid], exclusionTypes: replacement) }
        try expectEqual(try store.exclusionTypes(for: ids[0]), names)
        try expectEqual(try store.recordCaptured([original], exclusionTypes: replacement), [ids[0]])
        try expectEqual(try store.exclusionTypes(for: ids[0]), replacement)
        try expectEqual(try store.recordCaptured([original]), [ids[0]])
        try expectEqual(try store.exclusionTypes(for: ids[0]), [])
        try store.recordCaptured([original], exclusionTypes: names)
        try store.editText("edited", id: ids[0])
        try expectEqual(try store.exclusionTypes(for: ids[0]), [])
        let editedImage = ClipboardRepresentation(type: "public.png", data: Data([9]))
        try expect(!(try store.replaceImage(editedImage, id: ids[1], ifUnchanged: original.payload)))
        try expectEqual(try store.exclusionTypes(for: ids[1]), names)
        try expect(try store.replaceImage(editedImage, id: ids[1], ifUnchanged: image.payload))
        try expectEqual(try store.exclusionTypes(for: ids[1]), [])
        try store.stageDeletion([ids[2]])
        try expectEqual(try store.exclusionTypes(for: ids[2]), [])
        try expect(try store.undoDeletion())
        try expectEqual(try store.exclusionTypes(for: ids[2]), names)
        try store.delete(ids[2])
        let sql = try openFixtureConnection(url)
        defer { sqlite3_close(sql) }
        var query: OpaquePointer?
        defer { sqlite3_finalize(query) }
        try expectEqual(sqlite3_prepare_v2(sql, "SELECT 1 FROM clip_exclusion_types", -1, &query, nil), SQLITE_OK)
        try expectEqual(sqlite3_step(query), SQLITE_DONE)
    }

    private func testFilePreviewSource(_ directory: URL) throws {
        let url = directory.appendingPathComponent("history.sqlite")
        let store = try HistoryStore(url: url)
        typealias Format = ClipboardRepresentation
        let a = Format(type: "public.file-url", data: Data("file:///tmp/a.png".utf8))
        let b = Format(type: "public.file-url", data: Data("file:///tmp/b.png".utf8))
        let names = Format(type: "NSFilenamesPboardType", data: try PropertyListSerialization.data(
            fromPropertyList: ["/tmp/a.png", "/tmp/b.png"], format: .binary, options: 0))
        let first = Format(type: "public.png", data: Data([1, 2]))
        let second = Format(type: "public.png", data: Data([3, 4]))
        let limit = 4 * 1_024 * 1_024
        let large = Format(type: "public.tiff", data: Data(repeating: 4, count: limit + 1))
        let payload = ClipboardPayload(items: [
            .init(representations: [large, a, first, second]), .init(representations: [names, first]),
            .init(representations: [first]), .init(representations: [a, b, second]),
            .init(representations: [second, b, first])
        ])
        let id = try store.record(.init(kind: .file, title: "Group", payload: payload))
        let entry = try unwrap(store.entry(for: id))
        let source = try unwrap(store.filePreviewSource(for: entry) { _, _ in true })
        try expectEqual(source.references.items.map(\.representations), [[a], [names], [], [a, b], [b]])
        try expectEqual(source.images.map { $0 != nil }, [true, false, false, false, true])
        let start = try unwrap(source.images[0]), end = try unwrap(source.images[4])
        try expectEqual(try store.filePreviewImage(end), second)
        try expectEqual(try store.filePreviewImage(start), first)
        let attachments = try unwrap(store.fileAttachmentSource(for: entry) { types, _ in
            types.firstIndex(of: "public.png")
        })
        let standalone = try unwrap(attachments.images[2])
        let selected = [standalone, end]
        let bytes = standalone.size + end.size
        try expectEqual(try store.filePreviewImages(selected, maximumBytes: bytes), [first, second])
        try expectEqual(try store.filePreviewImages(selected, maximumBytes: bytes - 1), nil)
        try expectEqual(try store.filePreviewImages([end, standalone], maximumBytes: bytes), nil)
        try expectEqual(try store.filePreviewImages([end, end], maximumBytes: bytes), nil)
        try expectEqual(try store.payload(for: id), payload)
        try store.rename(id, title: "Renamed")
        try expect(try store.filePreviewSource(for: entry) { _, _ in true } == nil)
        try expectEqual(try store.filePreviewImage(end), second)
        let raw = try openFixtureConnection(url)
        defer { sqlite3_close(raw) }
        // Keep both tokens in use across a checkpoint. A live read transaction
        // on the previous version would keep the WAL from being truncated.
        try fixtureSQL(raw, "PRAGMA schema_version")
        try expectEqual(sqlite3_wal_checkpoint_v2(raw, "main", SQLITE_CHECKPOINT_TRUNCATE, nil, nil), SQLITE_OK)
        try store.stageDeletion([id])
        try expectEqual(try store.filePreviewImage(start), nil)
        try expectEqual(try store.filePreviewImages(selected, maximumBytes: bytes), nil)
        try expect(try store.undoDeletion())
        try expectEqual(try store.filePreviewImage(start), first)
        try expect(try store.editText("Replacement", id: id))
        try expectEqual(try store.filePreviewImage(end), nil)
        let replaced = try unwrap(store.entry(for: id))
        try expect(try store.filePreviewSource(for: replaced) { _, _ in true } == nil)

        let repeated = Format(type: names.type, data: Data(count: limit / 2))
        for extra in [false, true] {
            let formats = extra ? [repeated, repeated, a] : [repeated, repeated]
            let files = ClipboardPayload(items: [.init(representations: formats)])
            let key = try store.record(.init(kind: .file, title: "Boundary", payload: files))
            let row = try unwrap(store.entry(for: key))
            let result = try store.filePreviewSource(for: row) { _, _ in false }
            try expectEqual(result?.references.byteCount, extra ? nil : limit)
        }
        let old = ClipboardPayload(items: [.init(representations: [a, first])])
        let key = try store.record(.init(kind: .file, title: "Legacy", payload: old))
        let row = try unwrap(store.entry(for: key))
        let encoder = PropertyListEncoder()
        encoder.outputFormat = .xml
        let hex = try encoder.encode(old).map { String(format: "%02x", $0) }.joined()
        try fixtureSQL(raw, "UPDATE clip_payloads SET data = X'\(hex)' WHERE clip_id = \(key)")
        let legacy = try unwrap(store.filePreviewSource(for: row) { type, _ in type == first.type })
        try expectEqual(legacy.references.items.map(\.representations), [[a]])
        let token = try unwrap(legacy.images[0])
        try expectEqual(try store.filePreviewImage(token), first)
        try store.delete(key)
        try expectEqual(try store.filePreviewImage(token), nil)
    }

    private func testExclusionSample(_ directory: URL) throws {
        let url = directory.appendingPathComponent("history.sqlite")
        let store = try HistoryStore(url: url)
        let utf8 = "public.utf8-plain-text"
        let image = ClipboardRepresentation(type: "public.tiff", data: Data(repeating: 7, count: 1_100_000))
        let path = ClipboardRepresentation(type: "public.file-url", data: Data("file:///tmp/report.pdf".utf8))
        let names = ClipboardRepresentation(type: "NSFilenamesPboardType", data: try PropertyListSerialization.data(
            fromPropertyList: ["/tmp/photo.png"], format: .binary, options: 0))
        let first = Data(("ab字" + String(repeating: "x", count: 75_000)).utf8)
        let payload = ClipboardPayload(items: [
            .init(representations: [image, path]),
            .init(representations: [.init(type: utf8, data: first), names]),
            .init(representations: [.init(type: utf8, data: Data("last".utf8))])
        ])
        let id = try store.record(.init(kind: .file, title: "Group", payload: payload))
        let entry = try unwrap(store.entry(for: id))
        let sample = try unwrap(store.exclusionSample(for: entry, maximumTextBytes: 3))
        try expectEqual(sample.itemTypes, [[image.type, path.type], [utf8, names.type], [utf8]])
        try expectEqual(sample.firstUTF8, Data(first.prefix(4)))
        try expectEqual(sample.files?.items.map(\.representations), [[path], [names], []])
        try expectEqual(try store.payload(for: id), payload)
        try store.rename(id, title: "Changed")
        try expect(try store.exclusionSample(for: entry, maximumTextBytes: 3) == nil)

        let repeated = ClipboardItem(representations: [
            .init(type: names.type, data: Data(repeating: 0, count: 524_288))
        ])
        for extra in [false, true] {
            var items = [repeated, repeated]
            if extra { items.append(.init(representations: [path])) }
            let group = try store.record(.init(kind: .file, title: "Boundary", payload: .init(items: items)))
            let row = try unwrap(store.entry(for: group))
            let result = try unwrap(store.exclusionSample(for: row, maximumTextBytes: 8))
            try expectEqual(result.firstUTF8, nil)
            try expectEqual(result.files?.byteCount, extra ? nil : 1_048_576)
        }

        let draft = plain("legacy")
        let old = try store.record(draft)
        let row = try unwrap(store.entry(for: old))
        let encoder = PropertyListEncoder()
        encoder.outputFormat = .xml
        let hex = try encoder.encode(draft.payload).map { String(format: "%02x", $0) }.joined()
        let raw = try openFixtureConnection(url)
        defer { sqlite3_close(raw) }
        try fixtureSQL(raw, "UPDATE clip_payloads SET data = X'\(hex)' WHERE clip_id = \(old)")
        let result = try unwrap(store.exclusionSample(for: row, maximumTextBytes: 2))
        try expectEqual(result.firstUTF8, Data("leg".utf8))
        try expectEqual(result.files, nil)
        try store.stageDeletion([old])
        try expect(try store.exclusionSample(for: row, maximumTextBytes: 2) == nil)
    }

    private func testExclusionTypeArchives(_ directory: URL) throws {
        let source = try HistoryStore(url: directory.appendingPathComponent("source.sqlite"))
        let archive = directory.appendingPathComponent("archive.sqlite")
        let names = ["com.example.private", "com.example.variant"]
        let date = Date(timeIntervalSince1970: 1_700_000_000)
        let draft = plain("duplicate", date: date)
        try source.recordCaptured([draft], exclusionTypes: names)
        try source.exportArchive(to: archive)
        let store = try HistoryStore(url: directory.appendingPathComponent("local.sqlite"))
        try store.record(plain("shift destination IDs"))
        try store.importArchive(from: archive)
        let id = try unwrap(store.entries(search: "duplicate").first?.id)
        try expectEqual(try store.exclusionTypes(for: id), names)
        let other = ["com.example.other"]
        try store.recordCaptured([plain("duplicate", date: date.addingTimeInterval(30))], exclusionTypes: other)
        try store.importArchive(from: archive)
        try expectEqual(try store.exclusionTypes(for: id), other)
        let older = plain("duplicate", date: date.addingTimeInterval(-30))
        try store.recordCaptured([older], exclusionTypes: other)
        try store.importArchive(from: archive)
        try expectEqual(try store.exclusionTypes(for: id), names)
        try store.recordCaptured([older], exclusionTypes: other)
        do {
            let sql = try openFixtureConnection(archive)
            defer { sqlite3_close(sql) }
            try fixtureSQL(sql, "UPDATE clip_exclusion_types SET identifiers = X'610A620A630A64'")
            try expectError { try store.importArchive(from: archive) }
            try expectEqual(try store.exclusionTypes(for: id), other)
            try fixtureSQL(sql, "DROP TABLE clip_exclusion_types")
        }
        try store.importArchive(from: archive)
        try expectEqual(try store.exclusionTypes(for: id), [])
        let migrated = try HistoryStore(url: archive)
        let sourceID = try unwrap(migrated.entries().first?.id)
        try expectEqual(try migrated.exclusionTypes(for: sourceID), [])
        try expectEqual(try migrated.recordCaptured([draft], exclusionTypes: names), [sourceID])
        try expectEqual(try migrated.exclusionTypes(for: sourceID), names)
    }

    private func testHistoryUsageStatistics(_ directory: URL) throws {
        let url = directory.appendingPathComponent("statistics.sqlite")
        let existing = plain("Clip from before usage statistics", date: Date.now.addingTimeInterval(-60))
        let existingID = try HistoryStore(url: url).record(existing)
        let sql = try openFixtureConnection(url)
        defer { sqlite3_close(sql) }
        try fixtureSQL(sql, "DROP TABLE history_usage_statistics")

        let store = try HistoryStore(url: url)
        try expectEqual(try store.usageStatistics(), HistoryUsageStatistics())
        try expectEqual(try store.recordCaptured([]), [])
        try expectEqual(try store.recordCaptured([existing]), [existingID])
        _ = try store.record(plain("Ordinary non-capture record"))
        _ = try store.recordBatch([plain("Ordinary non-capture batch")])
        try expectEqual(try store.usageStatistics(), HistoryUsageStatistics())

        let first = plain("New captured clip")
        let sameText = try unwrap(first.text)
        let nativeEncoding: String.Encoding = UInt16(littleEndian: 1) == 1 ? .utf16LittleEndian : .utf16BigEndian
        let additionalFlavor = ClipboardRepresentation(type: "public.utf16-plain-text",
                                                        data: try unwrap(sameText.data(using: nativeEncoding)))
        let originalFlavor = try unwrap(first.payload.items.first?.representations.first)
        let equivalent = ClipDraft(kind: .text, title: sameText, text: sameText, payload: .init(items: [
            .init(representations: [originalFlavor, additionalFlavor]),
        ]))
        let second = plain("Another new capture")
        let ids = try store.recordCaptured([first, existing, equivalent, second, second])
        try expectEqual(ids.count, 5)
        try expectEqual(ids[0], ids[2])
        try expectEqual(ids[1], existingID)
        try expectEqual(ids[3], ids[4])
        try store.recordReuse(.copy)
        try store.recordReuse(.copy)
        try store.recordReuse(.paste)
        let expected = HistoryUsageStatistics(copies: 2, pastes: 1, newClips: 2)
        try expectEqual(try HistoryStore(url: url).usageStatistics(), expected)

        let invalid = ClipDraft(kind: .text, title: "Invalid", payload: ClipboardPayload(items: []))
        try expectError { _ = try store.recordCaptured([plain("Partial capture before invalid data"), invalid]) }
        try expectEqual(try store.entries(search: "Partial capture before invalid data"), [])
        try expectEqual(try store.usageStatistics(), expected)
        try fixtureSQL(sql, """
            CREATE TRIGGER fixture_reject_statistics BEFORE INSERT ON history_usage_statistics
            BEGIN SELECT RAISE(ABORT, 'fixture failed usage write'); END
            """)
        try expectError { _ = try store.recordCaptured([plain("Capture rolled back with statistics error")]) }
        try expectError { try store.recordReuse(.paste) }
        try fixtureSQL(sql, "DROP TRIGGER fixture_reject_statistics")
        try expectEqual(try store.entries(search: "Capture rolled back with statistics error"), [])
        try expectEqual(try store.usageStatistics(), expected)

        let archive = directory.appendingPathComponent("usage.ocarchive")
        try store.exportArchive(to: archive)
        try expectEqual(try store.usageStatistics(), expected)
        do {
            let archiveSQL = try openFixtureConnection(archive)
            defer { sqlite3_close(archiveSQL) }
            var query: OpaquePointer?
            defer { sqlite3_finalize(query) }
            let lookup = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'history_usage_statistics'"
            try expectEqual(sqlite3_prepare_v2(archiveSQL, lookup, -1, &query, nil), SQLITE_OK)
            try expectEqual(sqlite3_step(query), SQLITE_DONE)
        }
        let imported = try HistoryStore(url: directory.appendingPathComponent("imported.sqlite"))
        try imported.recordReuse(.paste)
        try imported.importArchive(from: archive)
        try imported.importArchive(from: archive)
        try expectEqual(try imported.usageStatistics(), HistoryUsageStatistics(pastes: 1))
        try expectEqual(try imported.entries().count, try store.entries().count)
        do {
            let archiveSQL = try openFixtureConnection(archive)
            defer { sqlite3_close(archiveSQL) }
            try fixtureSQL(archiveSQL, """
                CREATE TABLE history_usage_statistics (id INTEGER PRIMARY KEY, copies INTEGER, pastes INTEGER, new_clips INTEGER);
                INSERT INTO history_usage_statistics VALUES (1, 6, 11, 17)
                """)
        }
        try imported.importArchive(from: archive)
        try expectEqual(try imported.usageStatistics(), HistoryUsageStatistics(pastes: 1))

        let legacy = directory.appendingPathComponent("PasteNow.json")
        let legacyText = "Original item from a separate PasteNow history"
        let clip: [String: Any] = [
            "checksum": "usage-legacy", "baseUniformType": "public.text", "timestamp": 70.0, "text": legacyText,
            "pasteItemDataStructArray": [["type": "public.utf8-plain-text", "data": Data(legacyText.utf8).base64EncodedString()]],
        ]
        let export: [String: Any] = ["items": [clip], "lists": [], "applications": [], "excludeRules": []]
        try JSONSerialization.data(withJSONObject: export).write(to: legacy)
        try expectEqual(try store.importPasteNowExport(from: legacy), 1)
        try expectEqual(try store.usageStatistics(), expected)
        try store.delete(ids[0])
        try store.prune(maxCount: 1)
        try store.clear(keepingPinned: false)
        try expectEqual(try store.entries(), [])
        try expectEqual(try store.usageStatistics(), expected)

        try fixtureSQL(sql, """
            UPDATE history_usage_statistics SET copies = \(Int64.max - 1), pastes = \(Int64.max), new_clips = \(Int64.max - 1)
            """)
        try store.recordReuse(.copy)
        try store.recordReuse(.copy)
        try store.recordReuse(.paste)
        _ = try store.recordCaptured([plain("First overflow boundary clip"), plain("Second overflow boundary clip")])
        try expectEqual(try store.usageStatistics(),
                        HistoryUsageStatistics(copies: Int64.max, pastes: Int64.max, newClips: Int64.max))
    }

    private func testConcurrentHistoryUsageStatistics(_ directory: URL) throws {
        final class Failures: @unchecked Sendable {
            private let lock = NSLock()
            private var errors: [Error] = []

            func append(_ error: Error) { lock.withLock { errors.append(error) } }
            var first: Error? { lock.withLock { errors.first } }
        }

        let url = directory.appendingPathComponent("concurrent.sqlite")
        let stores = try [HistoryStore(url: url), HistoryStore(url: url)]
        let failures = Failures()
        let captureCount = 20
        DispatchQueue.concurrentPerform(iterations: captureCount) { index in
            let store = stores[index % stores.count]
            do {
                try store.recordReuse(.copy)
                try store.recordReuse(.paste)
                _ = try store.recordCaptured([plain("Shared concurrently copied text"), plain("Unique concurrent clip \(index)")])
            } catch {
                failures.append(error)
            }
        }
        if let failure = failures.first { throw failure }
        let reopened = try HistoryStore(url: url)
        let count = Int64(captureCount)
        try expectEqual(try reopened.usageStatistics(), HistoryUsageStatistics(copies: count, pastes: count, newClips: count + 1))
        try expectEqual(try reopened.entries().count, captureCount + 1)
    }

    private func testSampledFingerprintCollision(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let original = Data(repeating: 0, count: 8_192)
        var changed = original
        changed[4_096] = 1
        func draft(_ data: Data) -> ClipDraft {
            let representation = ClipboardRepresentation(type: "com.example.bytes", data: data)
            return .init(kind: .other, title: "Binary", payload: .init(items: [.init(representations: [representation])]))
        }
        let first = try store.record(draft(original))
        let second = try store.record(draft(changed))
        try expect(first != second)
        try expectEqual(try store.record(draft(original)), first)
        try expectEqual(try store.payload(for: second), draft(changed).payload)
        try expectEqual(try store.entries(pinnedFirst: false).map(\.id), [first, second])
    }

    private func testOrderedManualListsAndSmartFilters(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let first = try store.record(plain("Budget Draft", date: .now.addingTimeInterval(-100_000)))
        let second = try store.record(plain("Budget final"))
        let third = try store.record(plain("Budget attachment", source: "com.example.other"))
        let manualID = try store.createList(name: "Saved")
        let smartID = try store.createList(name: "Recent budgets", rule: .init(search: "budget", kinds: [.text], sourceBundleIDs: ["com.example.writer"], maxAgeDays: 1))
        try store.setMembership(true, entryID: first, listID: manualID)
        try store.setMembership(true, entryID: second, listID: manualID)
        try store.setMembership(true, entryID: third, listID: manualID)
        try expectEqual(try store.entries(listID: manualID).map(\.id), [third, second, first])
        try store.reorderMemberships([first, third], listID: manualID)
        try expectEqual(try store.entries(listID: manualID).map(\.id), [first, second, third])
        try expectEqual(try store.entries(listID: manualID, limit: 1, offset: 1).map(\.id), [second])
        try store.stageDeletion([second])
        try store.reorderMemberships([third, first], listID: manualID)
        try expectEqual(try store.entries(listID: manualID).map(\.id), [third, first])
        try expect(try store.undoDeletion())
        try expectEqual(try store.entries(listID: manualID).map(\.id), [third, second, first])
        try expectEqual(try store.entries(listID: smartID).map(\.id), [second])
        try expectEqual(try store.membershipIDs(for: second), [manualID])
        try expectError { try store.setMembership(true, entryID: second, listID: smartID) }
        try store.reorderLists([smartID, manualID])
        try expectEqual(try store.lists().map(\.id), [smartID, manualID])
        try store.touch(first)
        try expectEqual(try store.entries(listID: smartID).map(\.id), [first, second])
    }

    private func testListSnapshots(_ directory: URL) throws {
        let url = directory.appendingPathComponent("history.sqlite")
        let store = try HistoryStore(url: url)
        let other = try HistoryStore(url: url)
        let ids = try (0..<24).map { try store.createList(name: "List \($0)", rule: .init(search: "term\($0)")) }
        let original = try store.lists()
        let repeatRead = try store.lists()
        try expectEqual(original.map(\.id), ids)
        try expect(original.withUnsafeBufferPointer { rows in
            repeatRead.withUnsafeBufferPointer { $0.baseAddress == rows.baseAddress }
        })
        store.releaseCachedPages()
        let reloaded = try store.lists()
        try expect(original.withUnsafeBufferPointer { rows in
            reloaded.withUnsafeBufferPointer { $0.baseAddress != rows.baseAddress }
        })

        try store.updateList(ids[0], name: "Local")
        try expectEqual(try store.lists().first?.name, "Local")
        try expectEqual(original.first?.name, "List 0")
        let replacement = SmartListRule(search: "replacement")
        try other.updateList(ids[0], name: "Local", rule: replacement)
        try expectEqual(try store.lists().first?.rule, replacement)
        try other.deleteList(ids[1])
        try expectEqual(try store.lists().map(\.id), ids.filter { $0 != ids[1] })

        let handle = try openFixtureConnection(url)
        defer { sqlite3_close(handle) }
        // A decoding error after the threshold must leave no partial result.
        try fixtureSQL(handle, "UPDATE lists SET rule = x'7b' WHERE id = \(ids[23])")
        try expectError { _ = try store.lists() }
        try expectError { _ = try store.lists() }
        try other.updateList(ids[23], name: "Repaired")
        try expectEqual(try store.lists().last?.name, "Repaired")

        // Keep enough renamed rows for resetHistory's internal lists() to
        // qualify for caching, then force a rollback with an invalid name.
        try fixtureSQL(handle, """
            CREATE TRIGGER provisional_names BEFORE DELETE ON lists BEGIN
                UPDATE lists SET name = 'Provisional' WHERE id = OLD.id;
                SELECT RAISE(IGNORE);
            END;
            """)
        let committed = try store.lists()
        do {
            _ = try store.resetHistory(defaultLists: [.today: " "])
            throw CheckFailure(reason: "Invalid default list name accepted")
        } catch HistoryStoreError.invalidListName {}
        try expectEqual(try store.lists(), committed)
    }

    private func testCollectionSortModes(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let now = Date.now
        let a = try store.record(plain("Sample A", date: now.addingTimeInterval(-1)))
        let b = try store.record(plain("Sample B", date: now.addingTimeInterval(-2)))
        let c = try store.record(plain("Sample C", date: now.addingTimeInterval(-3)))
        let d = try store.record(plain("Sample D", date: now.addingTimeInterval(-4)))
        let e = try store.record(plain("Sample E", date: now.addingTimeInterval(-5)))
        let list = try store.createList(name: "Candidates")
        let smart = try store.createList(name: "Smart", rule: .init(search: "sample"))
        try store.setMembership(true, entryIDs: [c, d, e, a, b], listID: list)
        try store.setPinned(true, id: e)
        try expectEqual(try store.lists().first?.sortMode, .byTime)
        try expectEqual(try store.entries(listID: list).map(\.id), [a, b, c, d, e])
        try expectError { try store.setListSortMode(.manual, listID: smart) }

        try store.reorderMemberships([a, b], listID: list)
        try expectEqual(try store.lists().first?.sortMode, .byTime)
        try store.stageDeletion([b])
        try store.reorderMemberships([c, a], listID: list)
        try expectEqual(try store.lists().first?.sortMode, .manual)
        try expectEqual(try store.entries(listID: list).map(\.id), [c, a, d, e])
        try expect(try store.undoDeletion())
        try expectEqual(try store.entries(listID: list).map(\.id), [c, b, a, d, e])

        try store.touch(e, at: now)
        try expectEqual(try store.entries(search: "sample", listID: list).map(\.id), [e, a, b, c, d])
        try expectEqual(try store.entries(search: " \n", listID: list).map(\.id), [c, b, a, d, e])
        try store.setListSortMode(.byTime, listID: list)
        try expectEqual(try store.entries(listID: list).map(\.id), [e, a, b, c, d])
        try store.setListSortMode(.manual, listID: list)
        try expectEqual(try store.entries(listID: list).map(\.id), [c, b, a, d, e])

        try store.setListSortMode(.byTime, listID: list)
        try store.positionMembership(d, before: Int64.max, after: nil, listID: list)
        try expectEqual(try store.lists().first?.sortMode, .byTime)
        try store.positionMembership(d, before: a, after: e, listID: list)
        try expectEqual(try store.lists().first?.sortMode, .manual)
        try expectEqual(try store.entries(listID: list).map(\.id), [e, d, a, b, c])
        try store.positionMembership(c, before: Int64.max, after: a, listID: list)
        try expectEqual(try store.entries(listID: list).map(\.id), [e, d, a, c, b])
        let old = try store.record(plain("Sample old addition", date: .distantPast))
        try store.setMembership(true, entryID: old, listID: list)
        try expectEqual(try store.entries(listID: list).map(\.id), [old, e, d, a, c, b])
    }

    private func testHistoryPagesFromEnd(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let date = Date(timeIntervalSince1970: 100)
        let oldest = try store.record(plain("Sample oldest", date: date))
        let firstTie = try store.record(plain("Sample first tie", date: date.addingTimeInterval(10)))
        let secondTie = try store.record(plain("Sample second tie", date: date.addingTimeInterval(10)))
        let newest = try store.record(plain("Sample newest", date: date.addingTimeInterval(20)))
        let unrelated = try store.record(plain("Other topic", date: date.addingTimeInterval(-10)))
        try store.setPinned(true, id: oldest)
        try store.setPinned(true, id: secondTie)

        try expectEqual(try store.entries().map(\.id), [secondTie, oldest, newest, firstTie, unrelated])
        try expectEqual(try store.entries(limit: 3, offset: 1, fromEnd: true).map(\.id), [firstTie, newest, oldest])
        try expectEqual(try store.entries(pinnedOnly: true, fromEnd: true).map(\.id), [oldest, secondTie])
        try expectEqual(try store.entries(search: "sample", kind: .text, pinnedFirst: false,
                                          limit: 2, offset: 1, fromEnd: true).map(\.id), [firstTie, secondTie])
        try expectEqual(try store.entries(pinnedFirst: false, since: date, limit: 1, fromEnd: true).map(\.id), [oldest])

        let manual = try store.createList(name: "Manually ordered", sortMode: .manual)
        try store.setMembership(true, entryIDs: [firstTie, oldest, newest, secondTie], listID: manual)
        try store.reorderMemberships([firstTie, oldest, newest, secondTie], listID: manual)
        try expectEqual(try store.entries(listID: manual).map(\.id), [firstTie, oldest, newest, secondTie])
        try expectEqual(try store.entries(listID: manual, limit: 2, fromEnd: true).map(\.id), [secondTie, newest])
        try expectEqual(try store.entries(listID: manual, limit: 2, offset: 2, fromEnd: true).map(\.id), [oldest, firstTie])
        try expectEqual(try store.entries(search: "sample", listID: manual, fromEnd: true).map(\.id),
                        [oldest, firstTie, secondTie, newest])

        let smart = try store.createList(name: "Samples", rule: .init(search: "sample"))
        try expectEqual(try store.entries(listID: smart, limit: 3, fromEnd: true).map(\.id), [firstTie, newest, oldest])
        try store.stageDeletion([firstTie])
        try expectEqual(try store.entries(listID: smart, limit: 1, fromEnd: true).first?.id, newest)
        try expectEqual(try store.entries(listID: manual, offset: 2, fromEnd: true).map(\.id), [oldest])
        try expect(try store.undoDeletion())
        try expectEqual(try store.entries(listID: smart, limit: 1, fromEnd: true).first?.id, firstTie)
    }

    private func testPinCollectionRemoval(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("pins.sqlite"))
        let other = try store.createList(name: "Keep")
        let ids = try store.recordBatch([plain("first"), plain("second")], pinned: true)
        try store.setMembership(true, entryID: ids[0], listID: other)
        try store.setPinnedSortMode(.manual)
        try expect(try store.hasPinnedClips())
        try expectEqual(try store.entries(listID: other, clipID: ids[0]).map(\.id), [ids[0]])
        try expect(try store.entries(listID: other, clipID: ids[1]).isEmpty)
        try store.removePinnedCollection()
        try expect(!(try store.hasPinnedClips()))
        try expectEqual(try store.pinnedSortMode(), .byTime)
        try expectEqual(try store.countEntries(), 2)
        try expect(try store.entries(pinnedOnly: true, clipID: ids[1]).isEmpty)
        try expectEqual(try store.membershipIDs(for: ids[0]), [other])
        try expect(try store.payload(for: ids[1]) != nil)
    }

    private func testPinnedOrder(_ directory: URL) throws {
        let url = directory.appendingPathComponent("history.sqlite")
        let store = try HistoryStore(url: url)
        let baseline = Date(timeIntervalSince1970: 10_000)
        let a = try store.record(plain("Pinned newest", date: baseline.addingTimeInterval(30)))
        let b = try store.record(plain("Pinned middle", date: baseline.addingTimeInterval(20)))
        let c = try store.record(plain("Pinned oldest", date: baseline.addingTimeInterval(10)))
        try store.setPinned(true, entryIDs: [a, b, c, c, Int64.max])
        try store.reorderPinned([a, b, c])
        try expectEqual(try store.pinnedSortMode(), .byTime)
        try expectEqual(try store.entries(pinnedOnly: true).map(\.id), [a, b, c])

        try store.reorderPinned([c, b, a])
        try expectEqual(try store.pinnedSortMode(), .manual)
        try expectEqual(try store.entries(pinnedOnly: true, limit: 2).map(\.id), [c, b])
        try expectEqual(try store.entries(pinnedOnly: true, limit: 1, offset: 1, fromEnd: true).map(\.id), [b])
        try expectEqual(try store.entries(search: "Pinned", pinnedOnly: true).map(\.id), [a, b, c])
        try store.setPinned(true, id: b)
        try expectEqual(try store.entries(search: " \n", pinnedOnly: true).map(\.id), [c, b, a])

        let d = try store.recordPinned(plain("Pinned drop", date: baseline), before: a, after: b)
        try expectEqual(try store.entries(pinnedOnly: true).map(\.id), [c, b, d, a])
        try store.stageDeletion([b])
        try expectEqual(try store.entries(pinnedOnly: true).map(\.id), [c, d, a])
        try expect(try store.undoDeletion())
        try store.setPinned(false, id: c)
        try store.setPinned(true, id: c)
        let reopened = try HistoryStore(url: url)
        try expectEqual(try reopened.entries(pinnedOnly: true).map(\.id), [c, b, d, a])

        let archive = directory.appendingPathComponent("pinned.ocarchive")
        try reopened.exportArchive(to: archive)
        let imported = try HistoryStore(url: directory.appendingPathComponent("imported.sqlite"))
        _ = try imported.record(plain("Unpinned noise"))
        try imported.importArchive(from: archive)
        try expectEqual(try imported.pinnedSortMode(), .manual)
        try expectEqual(try imported.entries(pinnedOnly: true).map(\.title),
                        ["Pinned oldest", "Pinned middle", "Pinned drop", "Pinned newest"])
        try imported.setPinnedSortMode(.byTime)
        try expectEqual(try imported.entries(pinnedOnly: true).map(\.title),
                        ["Pinned newest", "Pinned middle", "Pinned oldest", "Pinned drop"])
    }

    private func testNativePinnedCollection(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("native-pinned.sqlite"))
        let earlier = Date(timeIntervalSince1970: 10_000)
        let a = try store.record(plain("Pinned A", date: earlier))
        let b = try store.record(plain("Pinned B", date: earlier.addingTimeInterval(1)))
        let c = try store.record(plain("Ordinary C", date: earlier.addingTimeInterval(2)))
        try store.setPinned(true, entryIDs: [a, b])
        try store.reorderPinned([a, b])
        let regular = try store.createList(name: "📌")
        try store.setMembership(true, entryIDs: [b, c], listID: regular)

        let url = directory.appendingPathComponent("native-pinned.json")
        let summary = try store.exportPasteNow(to: url)
        try expectEqual(summary.pinnedClipCount, 2)
        try expectEqual(summary.recordCount, 4)
        let json = try unwrap(try JSONSerialization.jsonObject(with: Data(contentsOf: url)) as? [String: Any])
        let lists = try unwrap(json["lists"] as? [[String: Any]])
        let nativePins = try unwrap(lists.first { $0["name"] as? String == "📌" })
        try expectEqual(nativePins["listType"] as? Int, 0)
        try expectEqual(nativePins["sortType"] as? Int, 1)

        let imported = try HistoryStore(url: directory.appendingPathComponent("imported-native-pinned.sqlite"))
        try expectEqual(try imported.importPasteNowExport(from: url), 3)
        try expectEqual(try imported.pinnedSortMode(), .manual)
        try expectEqual(try imported.entries(pinnedOnly: true).map(\.title), ["Pinned A", "Pinned B"])
        try expectEqual(try imported.entries(search: "Pinned", pinnedOnly: true).map(\.title), ["Pinned B", "Pinned A"])
        let regularImport = try unwrap(imported.lists().first { $0.name == "📌 (2)" })
        try expectEqual(Set(try imported.entries(listID: regularImport.id).map(\.title)), Set(["Pinned B", "Ordinary C"]))
        try expectEqual(try imported.importPasteNowExport(from: url), 3)
        try expectEqual(try imported.entries(pinnedOnly: true).map(\.title), ["Pinned A", "Pinned B"])

        try store.setPinned(false, entryIDs: [a, b])
        try store.setPinnedSortMode(.byTime)
        let ordinaryOnly = directory.appendingPathComponent("ordinary-only.json")
        try expectEqual(try store.exportPasteNow(to: ordinaryOnly).pinnedClipCount, 0)
        let ordinaryImport = try HistoryStore(url: directory.appendingPathComponent("imported-ordinary.sqlite"))
        try expectEqual(try ordinaryImport.importPasteNowExport(from: ordinaryOnly), 3)
        try expectEqual(try ordinaryImport.entries(pinnedOnly: true).count, 0)
        try expect(try ordinaryImport.lists().contains { $0.name == "📌 (2)" })
    }

    private func testCollectionSortArchiveCompatibility(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let older = try store.record(plain("Old member", date: .now.addingTimeInterval(-60)))
        let newer = try store.record(plain("New member"))
        let manual = try store.createList(name: "Manual", sortMode: .manual)
        let timed = try store.createList(name: "Time")
        for list in [manual, timed] {
            try store.setMembership(true, entryIDs: [newer, older], listID: list)
        }
        let archive = directory.appendingPathComponent("archive.ocarchive")
        try store.exportArchive(to: archive)
        let imported = try HistoryStore(url: directory.appendingPathComponent("imported.sqlite"))
        try imported.importArchive(from: archive)
        let importedLists = try imported.lists()
        try expectEqual(importedLists.map(\.sortMode), [.manual, .byTime])
        let importedManual = try unwrap(importedLists.first)
        try expectEqual(try imported.entries(listID: importedManual.id).map(\.title), ["Old member", "New member"])
        try imported.setListSortMode(.byTime, listID: importedManual.id)
        try imported.importArchive(from: archive)
        try expectEqual(try imported.lists().map(\.name), ["Manual", "Time"])
        try expectEqual(try imported.lists().first?.sortMode, .byTime)

        for version in [1, 2] {
            let legacy = directory.appendingPathComponent("legacy-\(version).ocarchive")
            try FileManager.default.copyItem(at: archive, to: legacy)
            let historyFile = try openFixtureConnection(legacy)
            defer { sqlite3_close(historyFile) }
            try fixtureSQL(historyFile, "ALTER TABLE lists DROP COLUMN sort_mode; PRAGMA user_version = \(version);")
            if version == 1 {
                try fixtureSQL(historyFile, "DROP TABLE clip_file_suffixes")
            }
            let legacyImport = try HistoryStore(url: directory.appendingPathComponent("legacy-import-\(version).sqlite"))
            try legacyImport.importArchive(from: legacy)
            try expectEqual(try legacyImport.lists().map(\.sortMode), [.manual, .manual])
            let migrated = try HistoryStore(url: legacy)
            try expectEqual(try migrated.lists().map(\.sortMode), [.manual, .manual])
            try expectEqual(try migrated.entries(listID: manual).map(\.id), [older, newer])
            let added = try migrated.createList(name: "New")
            try expectEqual(try migrated.lists().first(where: { $0.id == added })?.sortMode, .byTime)
        }
    }

    private func testAtomicCollectionMembership(_ directory: URL) throws {
        let url = directory.appendingPathComponent("history.sqlite")
        let store = try HistoryStore(url: url)
        let saved = try store.record(plain("Already saved"))
        let incoming = try store.recordBatch((0..<510).map { plain("Batch candidate \($0)") })
        let list = try store.createList(name: "Saved", sortMode: .manual)
        try store.setMembership(true, entryID: saved, listID: list)

        try expectError {
            try store.setMembership(true, entryIDs: Array(incoming.prefix(500)) + [Int64.max], listID: list)
        }
        try expectEqual(try store.entries(listID: list).map(\.id), [saved])

        try store.setMembership(true, entryIDs: [saved, incoming[0]] + incoming, listID: list)
        let expected = Array(incoming.reversed()) + [saved]
        try expectEqual(try store.entries(listID: list, limit: expected.count).map(\.id), expected)
        try store.setMembership(true, entryIDs: [incoming[2], saved, incoming[0]], listID: list)
        try expectEqual(try store.entries(listID: list, limit: expected.count).map(\.id), expected)

        let raw = try openFixtureConnection(url)
        defer { sqlite3_close(raw) }
        try fixtureSQL(raw, """
            CREATE TRIGGER prevent_final_membership_removal BEFORE DELETE ON memberships
            WHEN OLD.entry_id = \(incoming[500])
            BEGIN SELECT RAISE(ABORT, 'Test abort while removing clips'); END
            """)
        try expectError { try store.setMembership(false, entryIDs: incoming, listID: list) }
        try expectEqual(try store.entries(listID: list, limit: expected.count).map(\.id), expected)
        try store.setPinned(true, entryIDs: [saved, incoming[0]])
        try store.setHiddenFromHistory(true, entryIDs: incoming)
        try expectEqual(try store.membershipCounts(for: incoming + [incoming[0]]), [list: incoming.count])
        try expectError { try store.clearMemberships(for: incoming) }
        try expectEqual(try store.entry(for: incoming[0])?.isHiddenFromHistory, true)
        try expectEqual(try store.entry(for: incoming[0])?.isPinned, true)
        try expectEqual(try store.membershipCounts(for: incoming), [list: incoming.count])
        try fixtureSQL(raw, "DROP TRIGGER prevent_final_membership_removal")
        let secondList = try store.createList(name: "Also saved")
        try store.setMembership(true, entryIDs: [incoming[0]], listID: secondList)
        try store.clearMemberships(for: incoming)
        try expectEqual(try store.membershipCounts(for: incoming), [:])
        try expectEqual(try store.entry(for: incoming[0])?.isHiddenFromHistory, false)
        try expectEqual(try store.entry(for: incoming[0])?.isPinned, false)
        try expectEqual(try store.entry(for: saved)?.isPinned, true)
        try store.setMembership(true, entryIDs: incoming, listID: list)
        try store.setMembership(false, entryIDs: incoming, listID: list)
        try expectEqual(try store.entries(listID: list).map(\.id), [saved])
    }

    private func testMembershipSnapshots(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("members.sqlite"))
        let ids = try store.recordBatch((0..<510).map { plain("Member \($0)") })
        let saved = try store.createList(name: "Saved")
        let some = try store.createList(name: "Some")
        try store.setMembership(true, entryIDs: ids, listID: saved)
        try store.setMembership(true, entryIDs: [ids[1], ids[2]], listID: some)
        let selection = ids + [ids[2]]
        let request = HistorySearchCancellation()
        try expectEqual(try store.membershipCounts(for: [], cancellation: request), [:])
        _ = try store.stageDeletion([ids[0]], hidingCollectionMembers: true)
        try expectEqual(try store.membershipCounts(for: selection, cancellation: request), [saved: ids.count, some: 2])
        try expect(try store.undoDeletion())
        try store.stageDeletion([ids[0], ids[1]])
        let visible = [saved: ids.count - 2, some: 1]
        try expectEqual(try store.membershipCounts(for: selection), visible)
        try expectEqual(try store.membershipCounts(for: selection, cancellation: request), visible)
        request.cancel()
        do {
            _ = try store.membershipCounts(for: [], cancellation: request)
            throw CheckFailure(reason: "A cancelled membership read returned a result")
        } catch is CancellationError {}

        #if DEBUG
        let interrupt = HistorySearchCancellation { $0.cancel() }
        do {
            _ = try store.membershipCounts(for: selection, cancellation: interrupt)
            throw CheckFailure(reason: "An interrupted membership read returned partial counts")
        } catch is CancellationError {}

        // Remove every saved membership during the first SQLite batch.
        // The menu must see the original count even in its second batch.
        let first = DispatchSemaphore(value: 0)
        first.signal()
        let writer = DispatchGroup()
        let completedDuringScan = DispatchSemaphore(value: 0)
        let token = HistorySearchCancellation { _ in
            guard first.wait(timeout: .now()) == .success else { return }
            DispatchQueue.global().async(group: writer) {
                try? store.setMembership(false, entryIDs: ids, listID: saved)
            }
            if writer.wait(timeout: .now() + 5) == .success { completedDuringScan.signal() }
        }
        defer { writer.wait() }
        try expectEqual(try store.membershipCounts(for: selection, cancellation: token), visible)
        try expect(completedDuringScan.wait(timeout: .now()) == .success)
        try expectEqual(try store.membershipCounts(for: selection, cancellation: HistorySearchCancellation()), [some: 1])
        #endif
    }

    private func testSmartFileExtensions(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let primary = "com.example.finder"
        func fileURL(_ string: String) -> ClipboardItem {
            .init(representations: [.init(type: "public.file-url", data: Data(string.utf8))])
        }
        func recordFile(_ title: String, items: [ClipboardItem], source: String = primary) throws -> Int64 {
            try store.record(.init(kind: .file, title: title, sourceBundleID: source, payload: .init(items: items)))
        }
        let legacy = try PropertyListSerialization.data(fromPropertyList: ["relative/海报.SVG"], format: .binary, options: 0)
        let mixed = try recordFile("Mixed files", items: [
            fileURL("file:///tmp/Hidden%20folder/bundle.TAR%2EGZ"),
            .init(representations: [.init(type: "NSFilenamesPboardType", data: legacy)])
        ])
        let document = try recordFile("Document", items: [fileURL("file:///tmp/invoice.PdF")])
        _ = try recordFile("Wrong source", items: [fileURL("file:///tmp/report.pdf")], source: "com.example.editor")
        _ = try recordFile("Extra suffix", items: [fileURL("file:///tmp/document.pdf.tmp")])
        _ = try recordFile("Hidden without suffix", items: [fileURL("file:///tmp/.pdf")])
        _ = try store.record(plain("A filename invoice.pdf is only text"))

        let rule = SmartListRule(sourceBundleIDs: [primary], fileExtensions: ["*.Tar.Gz", ".PDF", "pdf"])
        try expectEqual(rule.fileExtensions, ["pdf", "tar.gz"])
        let collection = try store.createList(name: "Archives and documents", rule: rule)
        try expectEqual(Set(try store.entries(listID: collection).map(\.id)), [mixed, document])
        let svgList = try store.createList(name: "SVG", rule: .init(fileExtensions: ["SVG"]))
        try expectEqual(try store.entries(listID: svgList).map(\.id), [mixed])
        let gzList = try store.createList(name: "Compressed", rule: .init(fileExtensions: ["gz"]))
        try expectEqual(try store.entries(listID: gzList).map(\.id), [mixed])

        let archive = directory.appendingPathComponent("files.ocarchive")
        try store.exportArchive(to: archive)
        let imported = try HistoryStore(url: directory.appendingPathComponent("imported.sqlite"))
        try imported.importArchive(from: archive)
        let importedList = try unwrap(try imported.lists().first { $0.name == "Archives and documents" })
        try expectEqual(importedList.rule, rule)
        try expectEqual(Set(try imported.entries(listID: importedList.id).map(\.title)), ["Mixed files", "Document"])

        try store.editText("No longer a file", id: document)
        try expectEqual(try store.entries(listID: collection).map(\.id), [mixed])
        let legacyRule = Data(#"{"search":"legacy","kinds":[],"sourceBundleIDs":[]}"#.utf8)
        try expectEqual(try JSONDecoder().decode(SmartListRule.self, from: legacyRule),
                        SmartListRule(search: "legacy"))
    }

    private func testComposedSmartRules(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let calendar = Calendar.current
        let today = calendar.startOfDay(for: .now)
        let yesterday = try unwrap(calendar.date(byAdding: .day, value: -1, to: today))
        let longAgo = try unwrap(calendar.date(byAdding: .year, value: -2, to: today))
        let body = try store.record(plain("Café alpha", date: today))
        let metadata = try store.record(plain("Unrelated body", date: today.addingTimeInterval(1)))
        try store.rename(metadata, title: "Café alpha")
        let browser = try store.record(plain("Browser-qualified", date: today.addingTimeInterval(-0.25), source: "com.example.browser"))
        let file = try store.record(.init(kind: .file, title: "Archive", payload: .init(items: [
            .init(representations: [.init(type: "public.file-url", data: Data("file:///tmp/report.TAR.GZ".utf8))])
        ]), createdAt: yesterday))
        let unrelated = try store.record(plain("Report.TAR.GZ is only text", date: longAgo))

        let any = SmartListRule(matchMode: .any, conditions: [
            .containsText("ＣＡＦＥ alpha"), .sourceApps(["com.example.browser"]), .fileExtensions([".tar.gz"])
        ])
        let anyID = try store.createList(name: "Text, Browser or Archive", rule: any)
        try expectEqual(try store.entries(listID: anyID).map(\.id), [body, browser, file])
        try expectEqual(try store.entries(search: "browser-qualified", listID: anyID).map(\.id), [browser])
        try expectEqual(try store.entries(listID: anyID, limit: 1, offset: 1).map(\.id), [browser])

        let allID = try store.createList(name: "Both phrases today", rule: .init(matchMode: .all, conditions: [
            .containsText("café"), .containsText("alpha"), .calendarPeriod(.today), .kinds([.text])
        ]))
        try expectEqual(try store.entries(listID: allID).map(\.id), [body])
        let legacyID = try store.createList(name: "Old rule", rule: .init(search: "café alpha"))
        try expectEqual(try store.entries(listID: legacyID).map(\.id), [metadata, body])

        for condition in [SmartListRule.Condition.date(yesterday), .calendarPeriod(.yesterday)] {
            let dateID = try store.createList(name: "Yesterday", rule: .init(matchMode: .all, conditions: [condition]))
            try expectEqual(try store.entries(listID: dateID).map(\.id), [browser, file])
        }
        for period in [SmartListRule.CalendarPeriod.thisWeek, .thisMonth, .thisYear] {
            let periodID = try store.createList(name: "Period \(period)", rule: .init(matchMode: .all, conditions: [.calendarPeriod(period)]))
            let ids = try store.entries(listID: periodID).map(\.id)
            try expect(ids.contains(body) && !ids.contains(unrelated))
        }
        let emptyID = try store.createList(name: "All clips", rule: .init(matchMode: .any, conditions: []))
        try expectEqual(try store.entries(listID: emptyID).count, 5)

        let oldJSON = try JSONEncoder().encode(SmartListRule(search: "café alpha"))
        let oldFields = try unwrap(try JSONSerialization.jsonObject(with: oldJSON) as? [String: Any])
        try expectEqual(oldFields["search"] as? String, "café alpha")
        try expect(oldFields["conditions"] == nil)

        let legacyApps = (0..<70).map { "com.example.app\($0)" } + ["com.example.browser"]
        let wideLegacyJSON = try JSONSerialization.data(withJSONObject: [
            "search": String(repeating: " ", count: 4_096) + "ignored outside the search limit",
            "kinds": [], "sourceBundleIDs": legacyApps
        ])
        let wideLegacy = try JSONDecoder().decode(SmartListRule.self, from: wideLegacyJSON)
        try expectEqual(wideLegacy.sourceBundleIDs.count, legacyApps.count)
        let wideLegacyID = try store.createList(name: "Legacy app group", rule: wideLegacy)
        try expectEqual(try store.entries(listID: wideLegacyID).map(\.id), [browser])

        let archive = directory.appendingPathComponent("rules.ocarchive")
        try store.exportArchive(to: archive)
        let imported = try HistoryStore(url: directory.appendingPathComponent("imported.sqlite"))
        try imported.importArchive(from: archive)
        let importedList = try unwrap(try imported.lists().first { $0.name == "Text, Browser or Archive" })
        try expectEqual(importedList.rule, any)
        try expectEqual(try imported.entries(listID: importedList.id).map(\.title), ["Café alpha", "Browser-qualified", "Archive"])
    }

    private func testHexColors(_ directory: URL) throws {
        let color = ClipboardHexColor(red: 0xA0, green: 0xB1, blue: 0xC2)
        for text in ["a0b1c2", "#A0B1C2", "A0B1C2\n", "#a0b1c2\r\n", "#A0B1C2\u{2028}"] {
            try expectEqual(ClipboardHexColor.recognized(in: text), color)
        }
        for text in [" a0b1c2", "#a0b1c2 ", "#a0b1c2\n\n", "#abc", "#abcd", "#a0b1c200", "#a0-b12", "１２３４５６"] {
            try expectEqual(ClipboardHexColor.recognized(in: text), nil)
        }

        try expectEqual(ClipboardHexColor(text: " a0b1c2\n"), color)
        try expectEqual(ClipboardHexColor(text: "\t#abc\n")?.hexString, "#AABBCC")
        try expectEqual(ClipboardHexColor(text: "#AbC0"), .init(red: 0xAA, green: 0xBB, blue: 0xCC, alpha: 0))
        try expectEqual(ClipboardHexColor(text: "#A0B1C205")?.hexString, "#A0B1C205")
        try expectEqual(ClipboardHexColor(text: "#A0B1C2FF")?.hexString, "#A0B1C2")
        for text in ["abc", "abcd", "A0B1C200", "#A0+", "#A0B1C2Z", "#ＡＢＣ", "#\u{FE0F}abc"] {
            try expectEqual(ClipboardHexColor(text: text), nil)
        }

        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let id = try store.record(plain("Palette sample"))
        try store.editText("a0b1c2", id: id)
        try expectEqual(try store.entry(for: id)?.kind, .text)
        let editedHex = "a0b1c2\r\n"
        try store.editText(editedHex, id: id, recognizesHexColors: true)
        let recognized = try unwrap(store.entry(for: id))
        try expectEqual(recognized.kind, .color)
        try expectEqual(recognized.title, "#A0B1C2")
        try expectEqual(try store.payload(for: id), plain(editedHex).payload)

        try store.rename(id, title: "Palette sample")
        try store.editText("#000000", id: id, concealed: true, recognizesHexColors: true)
        try expectEqual(try store.entry(for: id)?.kind, .color)
        try expectEqual(try store.entry(for: id)?.title, "Palette sample")
        try expectEqual(try store.payload(for: id)?.items[0].representations.last?.type, "org.nspasteboard.ConcealedType")
        try store.editText("#abc", id: id, recognizesHexColors: true)
        try expectEqual(try store.entry(for: id)?.kind, .text)

        let rtf = ClipboardRepresentation(type: "public.rtf", data: Data("{\\rtf1 #ABCDEF}".utf8))
        try store.editText("#ABCDEF", id: id, formatted: rtf, recognizesHexColors: true)
        try expectEqual(try store.entry(for: id)?.kind, .richText)
        try expectEqual(try store.payload(for: id)?.items[0].representations.first, rtf)
    }

    private func testCountRetention(_ directory: URL) throws {
        let url = directory.appendingPathComponent("history.sqlite")
        let store = try HistoryStore(url: url)
        let now = Date(timeIntervalSince1970: 1_700_000_000)
        func add(_ value: String, _ secondsAgo: TimeInterval) throws -> Int64 {
            try store.record(plain(value, date: now.addingTimeInterval(-secondsAgo)))
        }
        func ids() throws -> [Int64] { try store.entries(pinnedFirst: false).map(\.id) }
        let pinned = try add("Pinned", 120)
        let saved = try add("Saved", 110)
        let hidden = try add("Hidden", 100)
        let stagedHide = try add("Hide later", 90)
        let pending = try add("Delete later", 80)
        let quarantined = try add("Unavailable", 70)
        let expired = try add("Expired", 61)
        let first = try add("First at cutoff", 60)
        let second = try add("Second at cutoff", 60)
        let latest = try add("Latest", 0)
        let list = try store.createList(name: "Keep")
        try store.setPinned(true, id: pinned)
        try store.setMembership(true, entryIDs: [saved, stagedHide, pinned], listID: list)
        try store.setHiddenFromHistory(true, entryIDs: [hidden])
        let batch = try store.stageDeletion([pending, stagedHide], hidingCollectionMembers: true)
        try expectEqual(batch.deletedIDs, [pending])
        try expectEqual(batch.hiddenIDs, [stagedHide])
        let raw = try openFixtureConnection(url)
        defer { sqlite3_close(raw) }
        try fixtureSQL(raw, "INSERT INTO quarantined_payloads VALUES (\(quarantined))")
        let protected = [stagedHide, hidden, saved, pinned]
        let budget = try store.entries().filter { $0.id != expired }.reduce(0) { $0 + $1.byteCount }
        try expect(try store.prune(maxCount: 7, maxAge: 60, maxBytes: budget, now: now))
        try expectEqual(try ids(), [latest, second, first] + protected)
        try expectEqual(try store.entry(for: saved)?.isHiddenFromHistory, true)
        try expect(try !store.prune(maxCount: 7, maxAge: 60, maxBytes: budget, now: now))
        try expect(try store.prune(maxCount: 6, maxBytes: budget))
        try expectEqual(try ids(), [latest, second] + protected)
        try expect(try store.prune(maxCount: 5))
        try expectEqual(try ids(), [latest] + protected)
        try expect(try store.prune(maxCount: .min, maxBytes: .max))
        try expectEqual(try ids(), protected)
        try expect(try !store.prune(maxCount: .max, maxBytes: .min))
        try expect(try store.undoDeletion())
        try fixtureSQL(raw, "DELETE FROM quarantined_payloads WHERE clip_id = \(quarantined)")
        try expectEqual(try ids(), [quarantined, pending] + protected)
        try expectEqual(try store.entry(for: stagedHide)?.isHiddenFromHistory, false)

        // Simulate several GiB of usage without allocating a matching payload.
        try fixtureSQL(raw, "UPDATE clips SET bytes = 4294967296 WHERE id = \(quarantined)")
        try expect(try !store.prune(maxCount: .max, maxBytes: .max))
        try expect(try store.prune(maxCount: .max, maxBytes: Int(UInt32.max)))
        try expectEqual(try ids(), [pending] + protected)
    }

    private func testOversizedClipRetention(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let now = Date(timeIntervalSince1970: 1_700_000_000)
        func add(_ value: String, at offset: TimeInterval) throws -> Int64 {
            try store.record(plain(value, date: now.addingTimeInterval(offset)))
        }
        func size(_ id: Int64) throws -> Int { try unwrap(store.entry(for: id)).byteCount }
        func ids() throws -> [Int64] { try store.entries(pinnedFirst: false).map(\.id) }

        let pinned = try add("Pinned", at: -3)
        let saved = try add("In a list", at: -2)
        let hidden = try add("Hidden", at: -1)
        let list = try store.createList(name: "Keep")
        try store.setPinned(true, id: pinned)
        try store.setMembership(true, entryIDs: [saved, pinned], listID: list)
        try store.setHiddenFromHistory(true, entryIDs: [hidden])
        let protected = [hidden, saved, pinned]
        let reserved = try size(pinned) + size(saved) + size(hidden)
        let pending = try add("Pending deletion", at: 6)
        try store.stageDeletion([pending])

        let oldest = try add("Oldest", at: 0)
        let older = try add("Older", at: 1)
        let newest = try add("Newest", at: 3)
        let free = try size(older) + size(newest)
        let budget = reserved + free
        let middle = try add(String(repeating: "m", count: free + 1), at: 2)
        let head = try add(String(repeating: "h", count: budget + 1), at: 4)
        try expect(try size(middle) > free && size(middle) <= budget)
        try expect(try !store.prune(maxCount: .max))
        try expectEqual(try ids(), [head, newest, middle, older, oldest] + protected)

        // Both eligible clips fit exactly. Neither oversized row takes a slot.
        try expect(try store.prune(maxCount: 5, maxBytes: budget))
        try expectEqual(try ids(), [newest, older] + protected)
        try expect(try !store.prune(maxCount: 5, maxBytes: budget))
        try expect(try store.prune(maxCount: 4, maxBytes: budget))
        try expectEqual(try ids(), [newest] + protected)

        // Each row fits individually. Crossing the byte limit by one must
        // still evict the oldest rows, even if a smaller old row could fit.
        let large = try add(String(repeating: "L", count: free), at: 5)
        let latest = try add("Latest", at: 5)
        let oneShort = try reserved + size(large) + size(latest) - 1
        try expect(try store.prune(maxCount: .max, maxBytes: oneShort))
        try expectEqual(try ids(), [latest] + protected)
        try expect(try store.prune(maxCount: .max, maxBytes: 0))
        try expectEqual(try ids(), protected)
        try expect(try store.undoDeletion())
        try expectEqual(try ids(), [pending] + protected)
    }

    private func testPruningAndEditKeepSavedIdentity(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let older = Date.now.addingTimeInterval(-100_000)
        let pinned = try store.record(plain("First pinned", date: older))
        let old = try store.record(plain("Expired", date: older))
        let saved = try store.record(plain("Saved to list", date: older))
        let list = try store.createList(name: "My List")
        try store.setMembership(true, entryID: saved, listID: list)
        let recent = try store.record(plain("Recently added"))
        try store.setPinned(true, id: pinned)
        try expect(try store.prune(maxCount: 3, maxAge: 86_400))
        try expect(try !store.prune(maxCount: 3, maxAge: 86_400))
        try expect(try store.payload(for: old) == nil)
        let changed = "Edited with\nmultiple lines"
        try store.editText(changed, id: recent)
        try expectEqual(try store.entries(search: "multiple lines").first?.id, recent)
        try expectEqual(try store.payload(for: recent), plain(changed).payload)
        try store.rename(recent, title: "User's title")
        let rtf = ClipboardRepresentation(type: "public.rtf", data: Data("{\\rtf1\\ansi \\b Formatted}".utf8))
        try store.editText("Formatted", id: recent, formatted: rtf, concealed: true)
        let formatted = try unwrap(store.entry(for: recent))
        try expectEqual(formatted.kind, .richText)
        try expectEqual(formatted.title, "User's title")
        try expectEqual(formatted.sourceBundleID, "com.example.writer")
        try expectEqual(try store.entries(search: "formatted").first?.id, recent)
        let edited = try unwrap(store.payload(for: recent)).items[0].representations
        try expectEqual(edited.first, rtf)
        try expectEqual(edited.last?.type, "org.nspasteboard.ConcealedType")
        try store.editText("Plain again", id: recent, concealed: true)
        try expectEqual(try store.entry(for: recent)?.kind, .text)
        try expectEqual(try store.payload(for: recent)?.items[0].representations.map(\.type),
                        ["public.utf8-plain-text", "org.nspasteboard.ConcealedType"])
        try expect(try store.prune(maxCount: 99, maxBytes: 0))
        try expect(try !store.prune(maxCount: 99, maxBytes: 0))
        try expectEqual(try store.entries().map(\.id), [pinned, saved])
        _ = try store.record(plain("Unsaved"))
        try store.clear()
        try expectEqual(try store.entries().map(\.id), [pinned, saved])
        try store.clear(keepingPinned: false)
        try expect(try store.entries().isEmpty)
        try expect(try store.entry(for: saved) == nil)
        let replacement = try store.record(plain("New ID"))
        try expect(replacement > recent)
        try store.maintainStorage()
    }

    private func testClipTitles(_ directory: URL) throws {
        try expectEqual(ClipDraft.suggestedTitle(for: ""), nil)
        try expectEqual(ClipDraft.suggestedTitle(for: "\n\r\n\u{2028}"), nil)
        try expectEqual(ClipDraft.suggestedTitle(for: "\n\t  \r\nnext"), "\t  ")
        let heading = "  标题 🫖  "
        for separator in ["\n", "\r\n", "\r", "\u{0085}", "\u{2028}", "\u{2029}"] {
            let body = separator + separator + heading + separator + "next"
            try expectEqual(ClipDraft.suggestedTitle(for: body), heading)
        }
        let long = String(repeating: "e\u{301}", count: 140)
        try expectEqual(ClipDraft.suggestedTitle(for: "\n" + long + "extra"), long)

        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let id = try store.record(plain("Before edit"))
        let manyLines = "\r\n" + heading + "\n" + String(repeating: "x\n", count: 524_288)
        try expectEqual(ClipDraft.suggestedTitle(for: manyLines), heading)
        try store.editText(manyLines, id: id)
        try expectEqual(try store.entry(for: id)?.title, "标题 🫖")
        try expect(try store.payload(for: id) == plain(manyLines).payload)
        let limit = String(repeating: "a", count: 1_024)
        try store.editText("  " + limit + "extra\nnext", id: id)
        try expectEqual(try store.entry(for: id)?.title, limit)

        let source = directory.appendingPathComponent("titles.json")
        let items: [[String: Any]] = ["\n" + long + "extra\rnext", "\n\r\n"].enumerated().map { index, body in
            ["checksum": "title-\(index)", "baseUniformType": "public.utf8-plain-text", "timestamp": 42.0,
             "text": body, "pasteItemDataStructArray": []]
        }
        let archive: [String: Any] = ["items": items, "lists": [], "applications": [], "excludeRules": []]
        try JSONSerialization.data(withJSONObject: archive).write(to: source)
        try expectEqual(try store.importPasteNowExport(from: source), 2)
        try expectEqual(Set(try store.entries().map(\.title)), Set([limit, long, "Text"]))
    }

    private func testIndexedTextEdit(_ directory: URL) throws {
        let url = directory.appendingPathComponent("history.sqlite")
        let store = try HistoryStore(url: url), other = try HistoryStore(url: url)
        let text = ClipboardRepresentation(type: "public.utf8-plain-text", data: Data("First".utf8))
        let extra = ClipboardRepresentation(type: "public.tiff", data: Data(repeating: 15, count: 600_000))
        let marker = ClipboardRepresentation(type: "org.nspasteboard.ConcealedType", data: Data())
        let mixed = ClipboardPayload(items: [.init(representations: [extra, text, marker])])
        let id = try store.record(.init(kind: .text, title: "Source", text: "First", payload: mixed))
        let snapshot = try unwrap(store.payloadLayout(for: id, maximumEncodedBytes: .max))
        let filtered = try store.payload(matching: snapshot) { $0 != extra.type }
        try expectEqual(filtered?.items, [ClipboardItem(representations: [text, marker])])
        let second = try store.record(.init(kind: .text, title: "Mixed", payload: .init(items: [
            .init(representations: [text]), .init(representations: [extra])
        ])))
        let secondSnapshot = try unwrap(store.payloadLayout(for: second, maximumEncodedBytes: .max))
        let subset = try store.payload(matching: secondSnapshot) { $0 == text.type }
        try expectEqual(subset?.items.map(\.representations), [[text], []])
        try expect(!(try store.editText("Wrong row", id: second, matching: snapshot)))
        try other.rename(id, title: "Preserve")
        try other.setPinned(true, id: id)
        try store.stageDeletion([id])
        try expect(try store.payload(matching: snapshot, including: { _ in true }) == nil)
        try expect(!(try store.editText("Expired", id: id, matching: snapshot)))
        try expect(try store.undoDeletion())
        let current = String(repeating: "a", count: 8_192)
        try expect(try store.editText(current, id: id, concealed: true, matching: snapshot))
        let version = try unwrap(store.payloadLayout(for: id, maximumEncodedBytes: .max))
        try expectEqual(try store.entry(for: id)?.title, "Preserve")
        try expectEqual(try store.entry(for: id)?.isPinned, true)
        try expectEqual(try store.payload(for: id)?.items.first?.representations.last, marker)
        let changed = String(repeating: "a", count: 4_096) + "b" + String(repeating: "a", count: 4_095)
        try expect(try other.editText(changed, id: id, concealed: true, matching: version))
        try expect(try other.editText(current, id: id, concealed: true))
        try expect(try store.payload(matching: version, including: { _ in true }) == nil)
        try expect(!(try store.editText("Stale", id: id, matching: version)))
        try expect(try store.entries(search: "Stale").isEmpty)
    }

    private func testGuardedTextEdit(_ directory: URL) throws {
        let url = directory.appendingPathComponent("history.sqlite")
        let store = try HistoryStore(url: url)
        let other = try HistoryStore(url: url)
        let concealed = ClipboardRepresentation(type: "org.nspasteboard.ConcealedType", data: Data())
        let text = ClipboardRepresentation(type: "public.utf8-plain-text", data: Data("Draft".utf8))
        let original = ClipboardPayload(items: [.init(representations: [text, concealed])])
        let id = try store.record(.init(kind: .text, title: "Draft", text: "Draft",
                                        sourceBundleID: "com.example.writer", payload: original))
        let list = try other.createList(name: "Saved")
        try other.setMembership(true, entryID: id, listID: list)
        try other.setPinned(true, id: id)
        try other.rename(id, title: "User title")

        // A format-only change in another editor invalidates a stale plain-text save.
        let rtf = ClipboardRepresentation(type: "public.rtf", data: Data("{\\rtf1\\ansi \\b Draft}".utf8))
        try expect(try other.editText("Draft", id: id, formatted: rtf, concealed: true, ifUnchanged: original))
        let rich = ClipboardPayload(items: [.init(representations: [rtf, text, concealed])])
        try expect(!(try store.editText("Stale", id: id, ifUnchanged: original)))
        try expectEqual(try store.payload(for: id), rich)
        try expectEqual(try store.entry(for: id)?.kind, .richText)
        try expect(try store.entries(search: "Stale").isEmpty)

        try store.stageDeletion([id])
        try expect(!(try store.editText("Pending", id: id, ifUnchanged: rich)))
        try expect(try store.undoDeletion())
        try expectEqual(try store.payload(for: id), rich)
        try expect(try store.editText("Draft", id: id, concealed: true, ifUnchanged: rich))
        try expectEqual(try other.payload(for: id), original)
        let saved = try unwrap(other.entries(listID: list).first)
        try expectEqual(saved.id, id)
        try expectEqual(saved.kind, .text)
        try expectEqual(saved.sourceBundleID, "com.example.writer")
        try expectEqual(saved.title, "User title")
        try expect(saved.isPinned)

        let expired = plain("Expired", date: Date.now.addingTimeInterval(-120))
        let expiredID = try store.record(expired)
        try other.prune(maxCount: 100, maxAge: 60)
        try expect(!(try store.editText("Expired edit", id: expiredID, ifUnchanged: expired.payload)))
        try expect(try store.entry(for: expiredID) == nil)
    }

    private func testReplaceImage(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let concealed = ClipboardRepresentation(type: "org.nspasteboard.ConcealedType", data: Data())
        let before = ClipboardRepresentation(type: "public.png", data: Data([1, 2, 3]))
        let after = ClipboardRepresentation(type: "public.png", data: Data([6, 7, 8, 9]))
        let oldAlternate = ClipboardRepresentation(type: "public.tiff", data: Data([4, 5]))
        let original = ClipboardPayload(items: [.init(representations: [before, oldAlternate, concealed])])
        let updated = ClipboardPayload(items: [.init(representations: [after, concealed])])
        let date = Date(timeIntervalSince1970: 1_000_000_000)
        let id = try store.record(.init(kind: .image, title: "Image fixture", text: "Searchable image name",
                                        sourceBundleID: "com.example.editor", payload: original, createdAt: date))
        let list = try store.createList(name: "Saved images")
        try store.rename(id, title: "Pinned image")
        try store.setPinned(true, id: id)
        try store.setMembership(true, entryID: id, listID: list)

        try expect(try store.replaceImage(after, id: id, ifUnchanged: original))
        try expectEqual(try store.payload(for: id), updated)
        let entry = try unwrap(store.entry(for: id))
        try expectEqual(entry.title, "Pinned image")
        try expectEqual(entry.createdAt, date)
        try expectEqual(entry.sourceBundleID, "com.example.editor")
        try expect(entry.isPinned)
        try expectEqual(try store.entries(search: "Searchable image name", listID: list).map(\.id), [id])
        try expect(!(try store.replaceImage(before, id: id, ifUnchanged: original)))
        try expectEqual(try store.payload(for: id), updated)

        try store.stageDeletion([id])
        try expect(!(try store.replaceImage(before, id: id, ifUnchanged: updated)))
        try expect(try store.undoDeletion())
        try expectEqual(try store.payload(for: id), updated)
        let duplicate = try store.record(.init(kind: .image, title: "Recopied image", payload: updated))
        try expectEqual(duplicate, id)
        try expectEqual(try store.entry(for: id)?.title, "Pinned image")
    }

    private func testReplaceImagePage(_ directory: URL) throws {
        let url = directory.appendingPathComponent("pages.sqlite")
        let store = try HistoryStore(url: url)
        let other = try HistoryStore(url: url)
        let text = ClipboardRepresentation(type: "public.utf8-plain-text", data: Data("Caption".utf8))
        let pdf = ClipboardRepresentation(type: "com.adobe.pdf", data: Data("%PDF".utf8))
        let png = ClipboardRepresentation(type: "public.png", data: Data([1, 2, 3]))
        let tiff = ClipboardRepresentation(type: "public.tiff", data: Data([3, 4, 5]))
        let edited = ClipboardRepresentation(type: "public.jpeg", data: Data([9, 8, 7, 6]))
        let markers = [
            ClipboardRepresentation(type: "org.nspasteboard.ConcealedType", data: Data()),
            ClipboardRepresentation(type: "com.agilebits.onepassword", data: Data([1])),
            ClipboardRepresentation(type: "net.antelle.keeweb", data: Data([2])),
            ClipboardRepresentation(type: "org.nspasteboard.TransientType", data: Data())
        ]
        func payload(_ rows: [[ClipboardRepresentation]]) -> ClipboardPayload {
            ClipboardPayload(items: rows.map { ClipboardItem(representations: $0) })
        }
        func tooLarge(_ operation: () throws -> Bool, line: Int = #line) throws {
            do { _ = try operation() } catch HistoryStoreError.selectionTooLarge { return }
            throw CheckFailure(reason: "line \(line): expected a combined size failure")
        }
        let file = ClipboardRepresentation(type: "public.file-url", data: Data("file:///sample.png".utf8))
        let mixed = payload([[pdf], [png, text, tiff] + markers, [text], [file, png]])
        let updated = payload([[pdf], [edited] + markers, [text], [file, png]])
        let smallID = try store.record(.init(kind: .image, title: "Mixed", payload: mixed))
        try expect(try !store.replaceImage(edited, id: smallID, ifUnchanged: mixed))
        for index in [-1, 0, 2, 3, 4, .max] {
            try expect(try !store.replaceImage(edited, id: smallID, itemAt: index, ifUnchanged: mixed, maximumBytes: .max))
        }
        try expect(try !store.replaceImage(text, id: smallID, itemAt: 1, ifUnchanged: mixed, maximumBytes: .max))
        try tooLarge {
            try store.replaceImage(edited, id: smallID, itemAt: 1, ifUnchanged: mixed, maximumBytes: updated.byteCount - 1)
        }
        try expectEqual(try store.payload(for: smallID), mixed)
        try expect(try store.replaceImage(edited, id: smallID, itemAt: 1, ifUnchanged: mixed, maximumBytes: updated.byteCount))
        try expectEqual(try other.payload(for: smallID), updated)
        try expect(try !other.replaceImage(tiff, id: smallID, itemAt: 1, ifUnchanged: mixed, maximumBytes: .max))

        let side = Data(repeating: 17, count: 70_000)
        let large = ClipboardRepresentation(type: png.type, data: side + Data([0]) + side)
        let changed = ClipboardRepresentation(type: png.type, data: side + Data([1]) + side)
        let original = payload([[png, tiff] + markers, [large], [pdf], [text]])
        let result = payload([[edited] + markers, [large], [pdf], [text]])
        let id = try store.record(.init(kind: .image, title: "Group", text: "Pages", payload: original))
        func layout() throws -> ClipboardPayloadLayout {
            try unwrap(store.payloadLayout(for: id, maximumEncodedBytes: .max))
        }
        let before = try layout()
        let list = try store.createList(name: "Images")
        try other.rename(id, title: "Marked up")
        try other.setPinned(true, id: id)
        try other.setMembership(true, entryID: id, listID: list)
        try expect(try !store.replaceImage(edited, id: smallID, itemAt: 0, ifUnchanged: before, maximumBytes: .max))
        for index in [-1, 2, 3, 4, .max] {
            try expect(try !store.replaceImage(edited, id: id, itemAt: index, ifUnchanged: before, maximumBytes: .max))
        }
        try store.stageDeletion([id])
        try expect(try !store.replaceImage(edited, id: id, itemAt: 0, ifUnchanged: before, maximumBytes: .max))
        try expect(try store.undoDeletion())
        try tooLarge {
            try store.replaceImage(edited, id: id, itemAt: 0, ifUnchanged: before, maximumBytes: result.byteCount - 1)
        }
        try expectEqual(try other.payload(matching: before), original)
        try expect(try store.replaceImage(edited, id: id, itemAt: 0, ifUnchanged: before, maximumBytes: result.byteCount))
        try expectEqual(try other.payload(matching: before), nil)
        let after = try layout()
        try expectEqual(try other.payload(matching: after), result)
        try expectEqual(try other.imageParts(for: id, matching: after)?[1].first?.data(), large.data)
        try expectEqual(try other.entries(search: "Pages", listID: list, pinnedOnly: true).first?.title, "Marked up")
        try expectEqual(try other.entries(pasteNowUniformType: edited.type).map(\.id), [id])
        try expectEqual(try other.record(.init(kind: .image, title: "Again", payload: result)), id)

        // Editing a sibling changes neither sampled fingerprint nor encoded
        // size. Reverting it restores the bytes but never the old revision.
        try expect(try other.replaceImage(changed, id: id, itemAt: 1, ifUnchanged: result, maximumBytes: .max))
        try expect(try !store.replaceImage(png, id: id, itemAt: 0, ifUnchanged: result, maximumBytes: .max))
        try expect(try !store.replaceImage(png, id: id, itemAt: 0, ifUnchanged: after, maximumBytes: .max))
        try expect(try other.replaceImage(large, id: id, itemAt: 1, ifUnchanged: layout(), maximumBytes: .max))
        try expectEqual(try store.payload(for: id), result)
        try expect(try !store.replaceImage(png, id: id, itemAt: 0, ifUnchanged: after, maximumBytes: .max))
    }

    private func testReversibleBatchDeletion(_ directory: URL) throws {
        let url = directory.appendingPathComponent("history.sqlite")
        let store = try HistoryStore(url: url)
        let pinnedDraft = plain("Pinned stage item")
        let pinned = try store.record(pinnedDraft)
        let saved = try store.record(plain("Saved stage item"))
        let aged = try store.record(plain("Aged stage item", date: .now.addingTimeInterval(-100_000)))
        let kept = try store.record(plain("Visible"))
        let collection = try store.createList(name: "Collection")
        try store.setPinned(true, id: pinned)
        try store.setMembership(true, entryID: saved, listID: collection)
        try store.setMembership(true, entryID: pinned, listID: collection)
        let originalOrder = try store.entries(listID: collection)

        try store.stageDeletion([pinned, saved, aged, pinned])
        try expect(try store.entry(for: pinned) == nil)
        try expect(try store.payload(for: pinned) == nil)
        try expect(try store.membershipIDs(for: pinned).isEmpty)
        try expect(try store.entries(search: "stage").isEmpty)
        try expect(try store.entries(listID: collection).isEmpty)
        try store.prune(maxCount: 1, maxAge: 86_400)
        try expectEqual(try store.entries().map(\.id), [kept])
        let reopened = try HistoryStore(url: url)
        try expect(try reopened.entry(for: aged) != nil)

        let archive = directory.appendingPathComponent("without-staged.ocarchive")
        try store.exportArchive(to: archive)
        let archived = try HistoryStore(url: archive)
        try expectEqual(try archived.entries().map(\.id), [kept])
        try expect(try archived.entries(listID: collection).isEmpty)
        try expect(try store.undoDeletion())
        try expectEqual(try store.entries(listID: collection), originalOrder)
        try expectEqual(try store.payload(for: pinned), pinnedDraft.payload)
        try expectEqual(try store.entries(search: "stage").count, 3)

        try store.stageDeletion([pinned])
        try store.stageDeletion([Int64.max])
        try expect(try store.undoDeletion())
        try store.stageDeletion([pinned])
        try store.stageDeletion([saved])
        try expect(try store.undoDeletion())
        try expect(try reopened.entry(for: pinned) == nil)
        try expectEqual(try store.membershipIDs(for: saved), [collection])

        try store.stageDeletion([kept])
        try expectEqual(try store.record(plain("Visible")), kept)
        try expect(try store.undoDeletion() == false)
        try store.stageDeletion([kept])
        try store.commitDeletion()
        try expect(try reopened.entry(for: kept) == nil)
        try expect(try store.undoDeletion() == false)
    }

    private func testExampleCreation(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("examples.sqlite"))
        let date = Date(timeIntervalSince1970: 1_750_000_000)
        let original = try store.record(plain("Already saved", date: date))
        let staged = try store.record(plain("Pending deletion", date: date))
        try store.rename(original, title: "Keep this label")
        try store.setHiddenFromHistory(true, entryIDs: [original])
        let before = try store.entries()
        let existingBytes = before.reduce(0) { $0 + $1.byteCount }
        try store.stageDeletion([staged])
        let sameText = ClipDraft(kind: .richText, title: "Formatted", text: "Already saved",
                                 payload: .init(items: [.init(representations: [
                                    .init(type: "public.rtf", data: Data("{\\rtf1 Already saved}".utf8))
                                 ])]))
        let samePayload = ClipDraft(kind: .other, title: "Different label", payload: plain("Already saved").payload)
        let duplicates = [plain("Already saved", source: "other"), sameText, samePayload, plain("Pending deletion")]
        let empty = try unwrap(store.addExamples(duplicates, maximumCount: 0, maximumBytes: 0))
        try expectEqual(empty.ids, [])
        try expectEqual(try store.undoExamples(empty), 0)

        let drafts = duplicates + [plain("One example"), plain("One example"), plain("Another example")]
        try expect(try store.addExamples(drafts, maximumCount: 3, maximumBytes: nil) == nil)
        try expect(try store.addExamples(drafts, maximumCount: .max, maximumBytes: existingBytes) == nil)
        try expectEqual(try store.entries(), before.filter { $0.id != staged })
        let batch = try unwrap(store.addExamples(drafts, maximumCount: 4, maximumBytes: nil))
        let added = try batch.ids.map { try unwrap(store.entry(for: $0)) }
        try expectEqual(added.compactMap(\.text), ["One example", "Another example"])
        try expectEqual(try store.usageStatistics(), HistoryUsageStatistics())
        try expectEqual(try store.pendingDeletionBatch().deletedIDs, [staged])
        try expectEqual(try store.undoExamples(batch), 2)
        try expectEqual(try store.undoExamples(batch), 0)

        let exact = existingBytes + added.reduce(0) { $0 + $1.byteCount }
        try expect(try store.addExamples(drafts, maximumCount: .max, maximumBytes: exact - 1) == nil)
        let fit = try unwrap(store.addExamples(drafts, maximumCount: 4, maximumBytes: exact))
        try expectEqual(try store.undoExamples(fit), 2)
        try expect(try store.undoDeletion())
        try expectEqual(try store.entries(), before)
    }

    private func testExampleUndo(_ directory: URL) throws {
        let url = directory.appendingPathComponent("examples.sqlite")
        let store = try HistoryStore(url: url)
        let other = try HistoryStore(url: url)
        let list = try store.createList(name: "Saved")
        let ordinary = try store.record(plain("Regular clip"))
        let drafts = (0..<12).map { plain("Example \($0)") }
        let batch = try unwrap(store.addExamples(drafts, maximumCount: .max, maximumBytes: nil))
        let separate = try unwrap(store.addExamples([plain("Separate batch")], maximumCount: .max, maximumBytes: nil))
        let ids = batch.ids
        try expectEqual(ids.count, drafts.count)
        try expectEqual(try other.undoExamples(batch), 0)
        try store.editText("Revised", id: ids[0])
        try store.rename(ids[1], title: "Retitled")
        try store.setMembership(true, entryIDs: [ids[2]], listID: list)
        try store.setPinned(true, entryIDs: [ids[3]])
        try expectEqual(try store.record(drafts[4]), ids[4]) // Identical timestamp and source.
        try expectEqual(try store.record(plain("Example 5", source: "changed")), ids[5])
        try store.setHiddenFromHistory(true, entryIDs: [ids[6]])
        try store.stageDeletion([ordinary, ids[7]])
        try store.setPinned(true, entryIDs: [ids[8]])
        try store.setPinned(false, entryIDs: [ids[8]])
        try other.rename(ids[9], title: "Edited in another window")
        try expectEqual(try store.undoExamples(batch), 2)
        try expectEqual(try store.pendingDeletionBatch().deletedIDs, [ordinary, ids[7]])
        try expect(try store.undoDeletion())
        try expectEqual(try store.undoExamples(batch), 0)
        try expectEqual(try store.undoExamples(separate), 1)
        try expectEqual(Set(try store.entries().map(\.id)), Set([ordinary] + Array(ids.prefix(10))))
        try expectEqual(try store.entries(listID: list).map(\.id), [ids[2]])
        try expectEqual(try store.entry(for: ids[0])?.text, "Revised")
        try expectEqual(try store.entry(for: ids[9])?.title, "Edited in another window")
    }

    private func testHistoryVisibility(_ directory: URL) throws {
        let url = directory.appendingPathComponent("history.sqlite")
        let store = try HistoryStore(url: url)
        let kept = try store.record(plain("Grouped lookup clip"))
        let loose = try store.record(plain("Loose lookup clip"))
        let untouched = try store.record(plain("Other lookup clip"))
        let saved = try store.createList(name: "Saved items", sortMode: .manual)
        let smart = try store.createList(name: "Smart lookup", rule: SmartListRule(search: "grouped"))
        try store.setMembership(true, entryID: kept, listID: saved)
        let initialStats = try store.usageStatistics()

        let batch = try store.stageDeletion([kept, loose, kept], hidingCollectionMembers: true)
        try expectEqual(batch.deletedIDs, [loose])
        try expectEqual(batch.hiddenIDs, [kept])
        try expectEqual(try store.entries(excludingHiddenFromHistory: true).map(\.id), [untouched])
        try expectEqual(try store.entries(search: "grouped").map(\.id), [kept])
        try expectEqual(try store.entries(listID: saved).map(\.id), [kept])
        try expectEqual(try store.entries(listID: smart).map(\.id), [kept])
        try expectEqual(try store.entry(for: kept)?.isHiddenFromHistory, true)
        try expectEqual(try HistoryStore(url: url).entry(for: kept)?.isHiddenFromHistory, false)
        try expect(try store.undoDeletion())
        try expectEqual(try store.entry(for: kept)?.isHiddenFromHistory, false)
        try expect(try store.entry(for: loose) != nil)

        _ = try store.stageDeletion([kept], hidingCollectionMembers: true)
        try expect(try store.stageDeletion([kept], hidingCollectionMembers: true).hiddenIDs.isEmpty)
        try expectEqual(try store.pendingDeletionBatch().hiddenIDs, [kept])
        _ = try store.stageDeletion([kept], hidingCollectionMembers: false)
        try expect(try store.entry(for: kept) == nil)
        try expect(try store.undoDeletion())
        try expectEqual(try store.entry(for: kept)?.isHiddenFromHistory, true)
        try expectEqual(try store.record(plain("Grouped lookup clip")), kept)
        try expectEqual(try store.entry(for: kept)?.isHiddenFromHistory, true)
        try expectEqual(try store.recordCaptured([plain("Grouped lookup clip")]), [kept])
        try expectEqual(try store.entry(for: kept)?.isHiddenFromHistory, false)
        try expectEqual(try store.membershipIDs(for: kept), [saved])

        _ = try store.stageDeletion([kept], hidingCollectionMembers: true)
        try store.setMembership(false, entryID: kept, listID: saved)
        try expectEqual(try store.entry(for: kept)?.isHiddenFromHistory, false)
        try expect(try store.pendingDeletionBatch().hiddenIDs.isEmpty)
        try store.setMembership(true, entryID: kept, listID: saved)
        _ = try store.stageDeletion([kept], hidingCollectionMembers: true)
        try store.commitDeletion()
        try store.deleteList(saved)
        try expect(try store.membershipIDs(for: kept).isEmpty)
        try expectEqual(try HistoryStore(url: url).entry(for: kept)?.isHiddenFromHistory, true)
        try expectEqual(try store.usageStatistics(), initialStats)
    }

    private func testCalendarRetention(_ directory: URL) throws {
        let zone = try unwrap(TimeZone(identifier: "America/Los_Angeles"))
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = zone
        func local(_ year: Int, _ month: Int, _ day: Int) throws -> Date {
            try unwrap(calendar.date(from: .init(year: year, month: month, day: day, hour: 11, minute: 15)))
        }
        let now = try local(2024, 3, 31)
        let feb = try local(2024, 2, 29)
        let age = try unwrap(HistoryAgeLimit.calendarMonths(1).maximumAge(at: now, timeZone: zone))
        try expectEqual(age, 31 * 86_400 - 3_600)
        try expectEqual(now.addingTimeInterval(-age), feb)
        try expectEqual(HistoryAgeLimit.days(30).maximumAge(at: now, timeZone: zone), 30 * 86_400)
        try expect(HistoryAgeLimit.unlimited.maximumAge(at: now) == nil)
        try expect(HistoryAgeLimit.calendarMonths(0).maximumAge(at: now) == nil)
        for (months, date, expected) in [
            (1, try local(2025, 3, 31), try local(2025, 2, 28)),
            (2, now, try local(2024, 1, 31)),
            (6, now, try local(2023, 9, 30)),
            (12, feb, try local(2023, 2, 28)),
            (1, try local(2024, 11, 30), try local(2024, 10, 30))
        ] {
            let interval = try unwrap(HistoryAgeLimit.calendarMonths(months).maximumAge(at: date, timeZone: zone))
            try expectEqual(date.addingTimeInterval(-interval), expected)
        }

        let store = try HistoryStore(url: directory.appendingPathComponent("dates.sqlite"))
        let old = feb.addingTimeInterval(-1)
        let expired = try store.record(plain("Expired", date: old))
        let boundary = try store.record(plain("At cutoff", date: feb))
        let saved = try store.record(plain("Saved", date: old))
        let pinned = try store.record(plain("Pinned", date: old))
        let list = try store.createList(name: "Keep")
        try store.setMembership(true, entryIDs: [saved], listID: list)
        try store.setPinned(true, id: pinned)
        try expect(try store.prune(maxCount: .max, maxAge: age, now: now))
        try expect(try !store.prune(maxCount: .max, maxAge: age, now: now))
        try expect(try store.entry(for: expired) == nil)
        try expectEqual(try store.entry(for: boundary)?.isHiddenFromHistory, false)
        try expectEqual(try store.entry(for: saved)?.isHiddenFromHistory, true)
        try expectEqual(try store.entries(listID: list).map(\.id), [saved])
        try expectEqual(try store.entry(for: pinned)?.isHiddenFromHistory, false)
    }

    private func testHistoryVisibilityRetention(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let now = Date(timeIntervalSince1970: 1_700_000_000)
        let old = now.addingTimeInterval(-600)
        let expiredGrouped = try store.record(plain("Old grouped", date: old))
        let expiredUngrouped = try store.record(plain("Old loose", date: old))
        let hidden = try store.record(plain("Old already hidden", date: old))
        let pinned = try store.record(plain("Old pinned", date: old))
        let grouped = try store.record(plain("Recent grouped", date: now))
        let loose = try store.record(plain("Recent loose", date: now))
        let list = try store.createList(name: "Keep")
        try store.setMembership(true, entryIDs: [expiredGrouped, grouped, pinned], listID: list)
        try store.setPinned(true, id: pinned)
        try store.setHiddenFromHistory(true, entryIDs: [hidden])

        try expect(try store.prune(maxCount: 100, maxAge: 60, now: now))
        try expect(try !store.prune(maxCount: 100, maxAge: 60, now: now))
        try store.setHiddenFromHistory(false, entryIDs: [expiredGrouped])
        try expect(try store.prune(maxCount: 100, maxAge: 60, now: now))
        try expect(try store.entry(for: expiredUngrouped) == nil)
        try expectEqual(try store.entry(for: expiredGrouped)?.isHiddenFromHistory, true)
        try expectEqual(try store.entry(for: pinned)?.isHiddenFromHistory, false)
        try expectEqual(try store.entry(for: grouped)?.isHiddenFromHistory, false)
        try store.clearHistory()
        try expect(try store.entry(for: loose) == nil)
        try expectEqual(try store.entries(excludingHiddenFromHistory: true).map(\.id), [pinned])
        try expectEqual(try store.entry(for: grouped)?.isHiddenFromHistory, true)
        try expectEqual(try store.entry(for: hidden)?.isHiddenFromHistory, true)
        try store.prune(maxCount: 0, maxBytes: 0, now: now)
        try expectEqual(Set(try store.entries().map(\.id)), Set([expiredGrouped, hidden, pinned, grouped]))
    }

    private func testHistoryVisibilityArchives(_ directory: URL) throws {
        let source = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let hidden = try source.record(plain("Hidden archive clip"))
        let visible = try source.record(plain("Visible archive clip"))
        let gone = try source.record(plain("Pending permanent removal"))
        let first = try source.createList(name: "First")
        let second = try source.createList(name: "Second")
        try source.setMembership(true, entryIDs: [hidden, visible], listID: first)
        try source.setMembership(true, entryIDs: [hidden, visible], listID: second)
        _ = try source.stageDeletion([hidden, gone], hidingCollectionMembers: true)
        let archive = directory.appendingPathComponent("history.ocarchive")
        let json = directory.appendingPathComponent("history.json")
        try expectEqual(try source.exportArchive(to: archive), 2)
        _ = try source.exportPasteNow(to: json)
        try expectEqual(try source.pendingDeletionBatch().hiddenIDs, [hidden])
        try expect(try source.undoDeletion())
        try expectEqual(try source.entry(for: hidden)?.isHiddenFromHistory, false)
        try expect(try source.entry(for: gone) != nil)

        for name in ["sqlite", "json"] {
            let imported = try HistoryStore(url: directory.appendingPathComponent("imported-\(name).sqlite"))
            _ = try imported.record(plain("Existing item with a different ID"))
            if name == "sqlite" { try imported.importArchive(from: archive) }
            else { _ = try imported.importPasteNowExport(from: json) }
            let grouped = try unwrap(imported.entries(search: "Hidden archive").first)
            try expect(grouped.id != hidden)
            try expectEqual(grouped.isHiddenFromHistory, true)
            try expectEqual(try imported.entries(search: "Visible archive").first?.isHiddenFromHistory, false)
            try expect(try imported.entries(search: "Pending permanent removal").isEmpty)
            try imported.setHiddenFromHistory(false, entryIDs: [grouped.id])
            if name == "sqlite" { try imported.importArchive(from: archive) }
            else { _ = try imported.importPasteNowExport(from: json) }
            try expectEqual(try imported.entry(for: grouped.id)?.isHiddenFromHistory, false)
        }
    }

    private func testPasteNowMigrationCollectionIdentity(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let export = directory.appendingPathComponent("PasteNow-Export.json")
        let name = "Imported from PasteNow"
        func writeExport(text: String, inOriginalList: Bool) throws {
            var clip: [String: Any] = [
                "checksum": text, "baseUniformType": "public.utf8-plain-text", "timestamp": 42.0,
                "pasteItemDataStructArray": [["type": "public.utf8-plain-text", "data": Data(text.utf8).base64EncodedString()]]
            ]
            if inOriginalList { clip["listName"] = name }
            let lists: [[String: Any]] = inOriginalList ? [["name": name, "listType": 0, "sortType": 1]] : []
            let archive: [String: Any] = ["items": [clip], "lists": lists, "applications": [], "excludeRules": []]
            try JSONSerialization.data(withJSONObject: archive).write(to: export)
        }

        try writeExport(text: "Ungrouped historical clip", inOriginalList: false)
        try expectEqual(try store.importPasteNowExport(from: export, collectionName: name), 1)
        let holdingID = try unwrap(store.lists().first?.id)
        try writeExport(text: "Clip from the matching list", inOriginalList: true)
        try expectEqual(try store.importPasteNowExport(from: export, collectionName: name), 1)
        try expectEqual(try store.importPasteNowExport(from: export, collectionName: "History from PasteNow"), 1)
        let lists = try store.lists()
        try expectEqual(lists.count, 2)
        let original = try unwrap(lists.first(where: { $0.id != holdingID }))
        try expect(original.name == name || original.name.hasPrefix(name + " ("))
        try expectEqual(try store.entries(listID: original.id).compactMap(\.text), ["Clip from the matching list"])

        try store.prune(maxCount: 1, maxAge: 86_400)
        let retained = try store.entries(listID: holdingID)
        try expectEqual(Set(retained.compactMap(\.text)), Set(["Ungrouped historical clip", "Clip from the matching list"]))
        try expect(retained.allSatisfy { $0.createdAt == Date(timeIntervalSinceReferenceDate: 42) })
    }

    private func testPasteNowSmartListMigration(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let calendar = Calendar.current
        let day = calendar.startOfDay(for: Date(timeIntervalSinceReferenceDate: 600_000_000))
        let nextDay = try unwrap(calendar.date(byAdding: .day, value: 1, to: day))
        let bundle = "com.example.smart-source"
        let bySource = try store.record(plain("Matching app only", date: day.addingTimeInterval(-1), source: bundle))
        let midnight = try store.record(plain("Next midnight", date: nextDay))
        let both = try store.record(plain("Matching app and date", date: day, source: bundle))
        _ = try store.record(plain("After the date", date: nextDay.addingTimeInterval(1)))
        let future = try store.record(plain("Future day", date: .now.addingTimeInterval(2 * 86_400)))
        let app = ["appBundleID": bundle]
        let date = ["creationDate": ["staticDate": day.timeIntervalSinceReferenceDate]]

        func list(_ name: String, compose: Int, predicates: [[String: Any]]) throws -> [String: Any] {
            let rule: [String: Any] = ["ruleName": name, "composeType": compose, "predicateTypes": predicates]
            let encoded = try JSONSerialization.data(withJSONObject: rule).base64EncodedString()
            return ["name": name, "listType": 1, "filterRuleData": encoded]
        }

        let lists = try [
            list("Any match", compose: 0, predicates: [app, date]),
            list("All match", compose: 1, predicates: [app, date]),
            list("From today", compose: 1, predicates: [["creationDate": ["dynamicDate": "today"]]]),
            list("Unsupported compound", compose: 1, predicates: [app, ["unknownCondition": "public.image"]])
        ]
        let archive: [String: Any] = ["items": [], "lists": lists, "applications": [], "excludeRules": []]
        let file = directory.appendingPathComponent("PasteNow-Export-Smart.json")
        try JSONSerialization.data(withJSONObject: archive).write(to: file)

        let summary = try store.importPasteNowExportSummary(from: file)
        try expectEqual(summary.clipCount, 0)
        try expectEqual(summary.smartListCount, 3)
        try expectEqual(summary.skippedSmartListCount, 1)
        let definitions = try store.lists()
        try expectEqual(Set(definitions.map(\.name)), Set(["Any match", "All match", "From today"]))
        let any = try unwrap(definitions.first(where: { $0.name == "Any match" }))
        let all = try unwrap(definitions.first(where: { $0.name == "All match" }))
        let today = try unwrap(definitions.first(where: { $0.name == "From today" }))
        try expectEqual(Set(try store.entries(listID: any.id).map(\.id)), Set([bySource, midnight, both]))
        try expectEqual(try store.entries(listID: all.id).map(\.id), [both])
        try expect(try store.entries(listID: today.id).contains(where: { $0.id == future }))
        try expectEqual(try store.membershipIDs(for: both), [])

        let nextCapture = try store.record(plain("New matching capture", date: day.addingTimeInterval(3_600), source: bundle))
        try expect(try store.entries(listID: all.id).contains(where: { $0.id == nextCapture }))
        try expectEqual(try store.importPasteNowExportSummary(from: file), summary)
        try expectEqual(try store.lists(), definitions)
    }

    private func testPasteNowSmartTextAndSuffix(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let long = try store.record(plain(String(repeating: "x", count: 140_000) + " CAFE"))
        _ = try store.record(plain("accented café"))
        let textType = "public.utf8-plain-text"
        let fileType = "public.file-url"

        func item(_ title: String, base: String, type: String, value: String, text: String?) -> [String: Any] {
            var result: [String: Any] = ["checksum": title, "baseUniformType": base, "timestamp": 63.0, "title": title,
                "pasteItemDataStructArray": [["type": type, "data": Data(value.utf8).base64EncodedString()]]]
            result["text"] = text
            return result
        }
        func list(_ name: String, _ predicate: [String: String]) throws -> [String: Any] {
            let rule: [String: Any] = ["ruleName": name, "composeType": 1, "predicateTypes": [predicate]]
            return ["name": name, "listType": 1,
                    "filterRuleData": try JSONSerialization.data(withJSONObject: rule).base64EncodedString()]
        }

        let items = [item("Exported width variant", base: textType, type: textType, value: "different raw payload", text: "Ｆｕｌｌｗｉｄｔｈ ＣＡＦＥ"),
                     item("No native text", base: textType, type: textType, value: "CAFÉ and CAFE", text: nil),
                     item("Original stored suffix", base: fileType, type: fileType, value: "file:///tmp/actual.png", text: "/tmp/Previous\n/tmp/Backup.TAR.GZ"),
                     item("Wrong native base", base: textType, type: fileType, value: "file:///tmp/other.tar.gz", text: "/tmp/other.tar.gz")]
        let lists = try [list("Case and width", ["containText": "CAFE"]), list("Terminal compound suffix", ["fileExtension": "  *..tar.gz  "])]
        let body: [String: Any] = ["items": items, "lists": lists, "applications": [], "excludeRules": []]
        let source = directory.appendingPathComponent("PasteNow-Export-Text.json")
        try JSONSerialization.data(withJSONObject: body).write(to: source)
        let summary = try store.importPasteNowExportSummary(from: source)
        try expectEqual(summary.smartListCount, 2)
        try expectEqual(summary.skippedSmartListCount, 0)

        let live = try store.record(plain("Recently copied CAFE"))
        let missingText = try unwrap(store.databasePage(search: .content("No native text")).rows.first)
        try expectEqual(missingText.text, nil)
        try expectEqual(missingText.textLength, 0)
        try expectEqual(try store.databasePage(search: .text("CAFÉ and CAFE")).total, 0)
        let textList = try unwrap(store.lists().first(where: { $0.name == "Case and width" }))
        let suffixList = try unwrap(store.lists().first(where: { $0.name == "Terminal compound suffix" }))
        let matches = try store.entries(listID: textList.id)
        try expect(matches.contains(where: { $0.id == long }))
        try expect(matches.contains(where: { $0.id == live }))
        try expect(matches.contains(where: { $0.title == "Exported width variant" }))
        try expectEqual(matches.count, 3)
        try expectEqual(try store.entries(listID: suffixList.id).map(\.title), ["Original stored suffix"])

        let archive = directory.appendingPathComponent("export.ocarchive")
        try store.exportArchive(to: archive)
        let restored = try HistoryStore(url: directory.appendingPathComponent("restored.sqlite"))
        try restored.importArchive(from: archive)
        let restoredText = try unwrap(restored.lists().first(where: { $0.name == textList.name }))
        let restoredSuffix = try unwrap(restored.lists().first(where: { $0.name == suffixList.name }))
        try expectEqual(Set(try restored.entries(listID: restoredText.id).map(\.title)), Set(matches.map(\.title)))
        try expectEqual(try restored.entries(listID: restoredSuffix.id).map(\.title), ["Original stored suffix"])
    }

    private func testPasteNowSmartTypes(_ directory: URL) throws {
        let database = directory.appendingPathComponent("history.sqlite")
        let store = try HistoryStore(url: database)
        let source = directory.appendingPathComponent("PasteNow-Export-Types.json")
        let sourceApp = "com.example.smart-types"
        func clip(_ title: String, primary: String, secondary: String? = nil, payloadType: String) -> [String: Any] {
            var data: [String: Any] = ["checksum": title, "timestamp": 142.0, "title": title,
                "baseUniformType": primary, "appBundleID": sourceApp,
                "pasteItemDataStructArray": [["type": payloadType, "data": Data(title.utf8).base64EncodedString()]]]
            data["secondaryUniformType"] = secondary
            return data
        }
        func list(_ name: String, type: String) throws -> [String: Any] {
            let rule: [String: Any] = ["ruleName": name, "composeType": 1,
                "predicateTypes": [["uniformType": type], ["appBundleID": sourceApp]]]
            return ["name": name, "listType": 1,
                    "filterRuleData": try JSONSerialization.data(withJSONObject: rule).base64EncodedString()]
        }
        let rows = [clip("Explicit image group", primary: "public.jpeg", secondary: "public.image", payloadType: "public.jpeg"),
                    clip("PDF without image group", primary: "com.adobe.pdf", payloadType: "com.adobe.pdf"),
                    clip("Native type differs from payload", primary: "public.image", payloadType: "public.utf8-plain-text"),
                    clip("Case-distinct identifier", primary: "PUBLIC.IMAGE", payloadType: "public.utf8-plain-text")]
        let lists = try [list("Exact image identifier", type: "public.image"), list("Exact PDF identifier", type: "com.adobe.pdf"),
                         list("Exact uppercase identifier", type: "PUBLIC.IMAGE"), list("Exact link identifier", type: "public.url"),
                         list("Exact text identifier", type: "public.text")]
        let body: [String: Any] = ["items": rows, "lists": lists, "applications": [], "excludeRules": []]
        try JSONSerialization.data(withJSONObject: body).write(to: source)
        let summary = try store.importPasteNowExportSummary(from: source)
        try expectEqual(summary.smartListCount, 5)
        try expectEqual(summary.skippedSmartListCount, 0)

        let pdf = ClipboardRepresentation(type: "com.adobe.pdf", data: Data("new local PDF".utf8))
        let localPDF = try store.record(ClipDraft(kind: .image, title: "Local PDF", sourceBundleID: sourceApp,
                                                 payload: .init(items: [.init(representations: [pdf])])))
        // Recreate the missing companion row of an older local history, then prepare its exact type rule.
        let raw = try openFixtureConnection(database)
        defer { sqlite3_close(raw) }
        try fixtureSQL(raw, "DELETE FROM clip_pastenow_types WHERE clip_id = \(localPDF)")
        let localRule = SmartListRule(matchMode: .all, conditions: [.pasteNowUniformType("com.adobe.pdf")])
        let localList = try store.createList(name: "Local exact PDF", rule: localRule)
        try expectEqual(try store.countEntries(pasteNowUniformType: "com.adobe.pdf", listID: localList), 2)
        try expect(try store.entries(listID: localList).contains(where: { $0.id == localPDF }))

        func recordLink(_ title: String, priority: String, includesURLName: Bool = false) throws {
            let url = ClipboardRepresentation(type: "public.url", data: Data("https://example.invalid/".utf8))
            let text = ClipboardRepresentation(type: "public.utf8-plain-text", data: Data(title.utf8))
            let name = ClipboardRepresentation(type: "public.url-name", data: Data("A link title".utf8))
            let payload = ClipboardPayload(items: [.init(representations: [url, text] + (includesURLName ? [name] : []))])
            _ = try store.record(ClipDraft(kind: .link, title: title, sourceBundleID: sourceApp, payload: payload,
                                          nativeTypeOrder: [priority, url.type, text.type, name.type]))
        }
        try recordLink("URL format announced first", priority: "public.url")
        try recordLink("Plain format announced first", priority: "public.utf8-plain-text")
        try recordLink("URL with name format", priority: "public.url", includesURLName: true)

        func assertExpected(_ target: HistoryStore) throws {
            let expected: [String: Set<String>] = [
                "Exact image identifier": ["Explicit image group", "Native type differs from payload"],
                "Exact uppercase identifier": ["Case-distinct identifier"],
                "Exact PDF identifier": ["PDF without image group", "Local PDF"],
                "Exact link identifier": ["URL format announced first", "URL with name format"],
                "Exact text identifier": ["Plain format announced first", "URL with name format"],
            ]
            for (name, titles) in expected {
                let list = try unwrap(target.lists().first(where: { $0.name == name }))
                try expectEqual(try target.countEntries(listID: list.id), titles.count)
                try expectEqual(Set(try target.entries(listID: list.id).map(\.title)), titles)
            }
        }
        try assertExpected(store)

        let archive = directory.appendingPathComponent("exact-types.ocarchive")
        try store.exportArchive(to: archive)
        let restored = try HistoryStore(url: directory.appendingPathComponent("restored.sqlite"))
        try restored.importArchive(from: archive)
        try restored.importArchive(from: archive)
        try assertExpected(restored)
    }

    private func testPasteNowExclusions(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let export = directory.appendingPathComponent("PasteNow-Export.json")
        let application: [String: Any] = ["appBundleID": "com.example.PrivateEditor", "enabled": false]
        let otherApplication: [String: Any] = ["appBundleID": "com.example.Writer", "enabled": true]
        let id = try unwrap(UUID(uuidString: "D80BD41F-AABE-4693-A71A-58C06F6A580D"))
        let expectedKinds: [PasteNowExclusions.Content.Kind] = [
            .filePathPrefix, .filePathContains, .fileNamePattern, .pasteboardType, .textContains, .textPrefix, .textRegex,
        ]
        let patterns = [" /tmp/私密 ", "/private/", "*.env", "public.image", "Résumé", "TOKEN=", #"^x\d+$"#]
        var rules: [[String: Any]] = zip(expectedKinds, patterns).map { kind, pattern in
            ["kind": kind.rawValue, "pattern": pattern, "enabled": true, "isCaseSensitive": false]
        }
        rules[0]["id"] = id.uuidString
        rules[0]["name"] = "Dossier privé"
        rules[0]["presetID"] = "native-folder"
        rules[0]["enabled"] = false
        rules[0]["isCaseSensitive"] = true
        rules[1]["name"] = NSNull()

        func writeExport(appRules: Any, contentRules: Any? = nil, items: [[String: Any]] = []) throws {
            var body: [String: Any] = ["items": items, "lists": [], "applications": [], "excludeRules": appRules]
            body["contentExcludeRules"] = contentRules
            try JSONSerialization.data(withJSONObject: body).write(to: export)
        }

        try writeExport(appRules: [application])
        let legacy = try store.importPasteNowExportSummary(from: export)
        try expectEqual(legacy.clipCount, 0)
        try expectEqual(legacy.exclusions.applications.map(\.appBundleID), ["com.example.PrivateEditor"])
        try expectEqual(legacy.exclusions.applications.map(\.enabled), [false])
        try expectEqual(legacy.exclusions.content, [])
        try expectEqual(legacy.exclusions.skippedCount, 0)

        let invalidRules: [Any] = [
            false,
            ["kind": "futureRule", "pattern": "x", "enabled": true, "isCaseSensitive": false],
            ["kind": "textContains", "pattern": "", "enabled": true, "isCaseSensitive": false],
            ["kind": "textPrefix", "pattern": String(repeating: "é", count: 513), "enabled": true, "isCaseSensitive": false],
            rules[0].merging(["id": "invalid-uuid"], uniquingKeysWith: { _, invalid in invalid }),
        ]
        try writeExport(appRules: [application, NSNull(), otherApplication], contentRules: invalidRules + rules)
        let result = try store.importPasteNowExportSummary(from: export)
        try expectEqual(result.clipCount, 0)
        try expectEqual(result.smartListCount, 0)
        try expectEqual(try store.lists(), [])
        try expectEqual(result.exclusions.skippedCount, invalidRules.count + 1)
        try expectEqual(result.exclusions.applications.map(\.enabled), [false, true])
        let imported = result.exclusions.content
        try expectEqual(imported.map(\.kind), expectedKinds)
        try expectEqual(imported.map(\.pattern), patterns)
        try expectEqual(imported.first?.id, id)
        try expectEqual(imported.first?.name, "Dossier privé")
        try expectEqual(imported.first?.presetID, "native-folder")
        try expectEqual(imported.first?.enabled, false)
        try expectEqual(imported.first?.isCaseSensitive, true)
        try expectEqual(imported[1].id, nil)
        try expectEqual(imported[1].name, nil)
        try expectEqual(imported[1].presetID, nil)
        try expectEqual(imported[1].enabled, true)
        try expectEqual(imported[1].isCaseSensitive, false)

        let tooManyApps: [Any] = [NSNull()] + Array(repeating: otherApplication, count: 512)
        let tooManyContent = Array(repeating: rules[1], count: 515)
        try writeExport(appRules: tooManyApps, contentRules: tooManyContent)
        let limited = try store.importPasteNowExportSummary(from: export)
        try expectEqual(limited.exclusions.applications.count, 511)
        try expectEqual(limited.exclusions.content.count, 512)
        try expectEqual(limited.exclusions.skippedCount, 5)

        let clipText = "Clip retained despite malformed exclusion data"
        let clip: [String: Any] = [
            "checksum": "imported-clipboard-row", "baseUniformType": "public.text", "timestamp": 42.0, "text": clipText,
            "pasteItemDataStructArray": [["type": "public.utf8-plain-text", "data": Data(clipText.utf8).base64EncodedString()]],
        ]
        try writeExport(appRules: [application, 42], contentRules: ["notAnArray": true], items: [clip])
        let partial = try store.importPasteNowExportSummary(from: export)
        try expectEqual(partial.clipCount, 1)
        try expectEqual(partial.exclusions.applications.count, 1)
        try expectEqual(partial.exclusions.content, [])
        try expectEqual(partial.exclusions.skippedCount, 2)
        try expectEqual(try store.entries().compactMap(\.text), [clipText])

        try writeExport(appRules: ["notAnArray": true], contentRules: NSNull())
        try expectError { _ = try store.importPasteNowExportSummary(from: export) }
    }

    private func testPasteNowExportInteroperability(_ directory: URL) throws {
        let url = directory.appendingPathComponent("history.sqlite")
        let store = try HistoryStore(url: url)
        let export = directory.appendingPathComponent("PasteNow-History.json")
        let sourceName = "Synthetic writer"
        let bundleID = "com.example.clipboard-writer"
        let plainType = "public.utf8-plain-text"
        let longText = "Native interoperability text " + String(repeating: "积木 café ", count: 450) + "last word"
        let richText = "Native interoperability RTF"
        let rtf = Data(#"{\rtf1\ansi \b Native interoperability RTF\b0}"#.utf8)
        let png = try unwrap(Data(base64Encoded: "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGOQqDoCAAIEAVcy1b20AAAAAElFTkSuQmCC"))
        let title = "Custom export title"
        let dates = [-42.125, 117.75, 1_002.5, 2_005.625].map(Date.init(timeIntervalSinceReferenceDate:))

        func item(_ type: String, _ data: Data) -> ClipboardItem {
            ClipboardItem(representations: [.init(type: type, data: data)])
        }

        let plainItem = item(plainType, Data(longText.utf8))
        let richItem = ClipboardItem(representations: [
            .init(type: "public.rtf", data: rtf),
            .init(type: plainType, data: Data(richText.utf8)),
        ])
        let imageItem = item("public.png", png)
        let firstSplit = item(plainType, Data("Native batch first".utf8))
        let secondSplit = item(plainType, Data("Native batch second".utf8))
        let drafts: [ClipDraft] = [
            .init(kind: .text, title: "Automatic title", text: longText, sourceApp: sourceName, sourceBundleID: bundleID,
                  payload: .init(items: [plainItem]), createdAt: dates[0]),
            .init(kind: .richText, title: richText, text: richText, sourceApp: sourceName, sourceBundleID: bundleID,
                  payload: .init(items: [richItem]), createdAt: dates[1]),
            .init(kind: .image, title: "Automatic image", payload: .init(items: [imageItem]), createdAt: dates[2]),
            .init(kind: .text, title: "Automatic batch", payload: .init(items: [firstSplit, secondSplit]), createdAt: dates[3]),
        ]
        let ids = try store.recordBatch(drafts)
        try store.rename(ids[0], title: title)
        try store.setPinned(true, id: ids[2])
        try store.recordReuse(.paste)

        let manualName = "Native manual order"
        let alternateName = "Native second membership"
        let smartName = "Native compatible smart list"
        let unsupportedName = "Open Clipboard rolling window"
        let manual = try store.createList(name: manualName, sortMode: .manual)
        let alternate = try store.createList(name: alternateName)
        try store.setMembership(true, entryIDs: [ids[0], ids[1], ids[2]], listID: manual)
        try store.reorderMemberships([ids[2], ids[0], ids[1]], listID: manual)
        try store.setMembership(true, entryID: ids[0], listID: alternate)
        let smart = SmartListRule(matchMode: .all, conditions: [.pasteNowContainsText("interoperability")])
        _ = try store.createList(name: smartName, rule: smart)
        _ = try store.createList(name: unsupportedName, rule: SmartListRule(matchMode: .all, conditions: [.pastDays(13)]))

        let unreadable = try store.record(plain("Unreadable export fixture"))
        do {
            let sql = try openFixtureConnection(url)
            defer { sqlite3_close(sql) }
            try fixtureSQL(sql, "UPDATE clip_payloads SET data = X'00' WHERE clip_id = \(unreadable)")
        }

        let summary = try store.exportPasteNow(to: export)
        try expectEqual(summary.recordCount, 7)
        try expectEqual(summary.splitClipCount, 1)
        try expectEqual(summary.additionalMembershipCount, 2)
        try expectEqual(summary.skippedSmartListCount, 1)
        try expectEqual(summary.skippedClipCount, 1)
        try expectEqual(summary.pinnedClipCount, 1)
        let bytes = try Data(contentsOf: export)
        try expectEqual(try store.exportPasteNow(to: export), summary)
        try expectEqual(try Data(contentsOf: export), bytes)

        let envelope = try unwrap(try JSONSerialization.jsonObject(with: bytes) as? [String: Any])
        let rows = try unwrap(envelope["items"] as? [[String: Any]])
        let lists = try unwrap(envelope["lists"] as? [[String: Any]])
        let applications = try unwrap(envelope["applications"] as? [[String: Any]])
        try expectEqual((envelope["excludeRules"] as? [Any])?.count, 0)
        try expectEqual(rows.count, summary.recordCount)
        let source = try unwrap(applications.first { $0["bundleID"] as? String == bundleID })
        try expectEqual(source["name"] as? String, sourceName)
        try expect(source["path"] is String)
        try expect(Data(base64Encoded: try unwrap(source["icon"] as? String)) != nil)
        for list in lists {
            try expect(list["name"] is String && list["listType"] is Int && list["listStyle"] is Int && list["sortWeight"] is Int)
        }
        try expect(!lists.contains { $0["listType"] as? Int == -1 })
        try expect(!lists.contains { $0["name"] as? String == unsupportedName })
        let smartList = try unwrap(lists.first { $0["name"] as? String == smartName })
        try expectEqual(smartList["listType"] as? Int, 1)
        try expect(Data(base64Encoded: try unwrap(smartList["filterRuleData"] as? String)) != nil)
        let checksums = try rows.map { try unwrap($0["checksum"] as? String) }
        try expect(checksums.allSatisfy { !$0.isEmpty })
        try expectEqual(Set(checksums).count, rows.count)
        for row in rows {
            try expect(row["baseUniformType"] is String && row["colorHex"] is Int &&
                       row["copyCount"] is Int && row["timestamp"] is Double && row["removedFromAll"] is Bool)
        }

        func matchingRows(for expected: ClipboardItem) throws -> [[String: Any]] {
            try rows.filter { row in
                let formats = try unwrap(row["pasteItemDataStructArray"] as? [[String: String]])
                let representations = try formats.map { format in
                    ClipboardRepresentation(type: try unwrap(format["type"]),
                                            data: try unwrap(Data(base64Encoded: try unwrap(format["data"]))))
                }
                return ClipboardItem(representations: representations) == expected
            }
        }

        let textRows = try matchingRows(for: plainItem)
        try expectEqual(textRows.count, 2)
        try expectEqual(Set(textRows.compactMap { $0["listName"] as? String }), Set([manualName, alternateName]))
        try expectEqual(Set(textRows.compactMap { $0["removedFromAll"] as? Bool }), Set([false, true]))
        for row in textRows {
            try expectEqual(row["title"] as? String, title)
            try expectEqual(row["text"] as? String, longText)
            try expectEqual(row["timestamp"] as? Double, dates[0].timeIntervalSinceReferenceDate)
            try expectEqual(row["appBundleID"] as? String, bundleID)
        }
        let otherItems = [richItem, imageItem, firstSplit, secondSplit]
        let otherDates = [dates[1], dates[2], dates[3], dates[3]]
        for (expected, date) in zip(otherItems, otherDates) {
            let originals = try matchingRows(for: expected)
            if expected == imageItem {
                try expectEqual(originals.count, 2)
                let pinnedCopy = try unwrap(originals.first { $0["listName"] as? String == "📌" })
                try expectEqual(pinnedCopy["removedFromAll"] as? Bool, false)
                try expectEqual(pinnedCopy["timestamp"] as? Double, date.timeIntervalSinceReferenceDate)
                try expectEqual(pinnedCopy["sortOrder"] as? Int64, nil)
                continue
            }
            try expectEqual(originals.count, 1)
            let row = try unwrap(originals.first)
            try expectEqual(row["title"] as? String, nil)
            try expectEqual(row["timestamp"] as? Double, date.timeIntervalSinceReferenceDate)
            try expectEqual(row["removedFromAll"] as? Bool, false)
        }
        let order = try [imageItem, plainItem, richItem].map { expected -> Int64 in
            let row = try unwrap(matchingRows(for: expected).first { $0["listName"] as? String == manualName })
            return try unwrap(row["sortOrder"] as? Int64)
        }
        try expectEqual(order, order.sorted())
        try expectEqual(Set(order).count, 3)

        let imported = try HistoryStore(url: directory.appendingPathComponent("imported.sqlite"))
        let result = try imported.importPasteNowExportSummary(from: export)
        try expectEqual(result.clipCount, 5)
        try expectEqual(result.smartListCount, 1)
        let entries = try imported.entries()
        try expectEqual(entries.count, 5)
        try expectEqual(try imported.usageStatistics(), HistoryUsageStatistics())
        let targetLists = try imported.lists()
        let importedManual = try unwrap(targetLists.first { $0.name == manualName })
        let importedAlternate = try unwrap(targetLists.first { $0.name == alternateName })
        try expectEqual(importedManual.sortMode, .manual)
        try expectEqual(targetLists.first { $0.name == smartName }?.rule, smart)
        let importedIDs = try ([plainItem] + otherItems).map { expected -> Int64 in
            let matches = try entries.filter { try imported.payload(for: $0.id) == ClipboardPayload(items: [expected]) }
            try expectEqual(matches.count, 1)
            return try unwrap(matches.first?.id)
        }
        try expectEqual(try imported.entries(listID: importedManual.id).map(\.id), [importedIDs[2], importedIDs[0], importedIDs[1]])
        try expectEqual(try imported.entries(listID: importedAlternate.id).map(\.id), [importedIDs[0]])
        let importedText = try unwrap(imported.entry(for: importedIDs[0]))
        try expectEqual(importedText.title, title)
        try expect(importedText.hasCustomTitle)
        try expectEqual(importedText.sourceBundleID, bundleID)
        try expectEqual(importedText.sourceApp, sourceName)
        try expectEqual(try imported.entry(for: importedIDs[1])?.kind, .richText)
        try expectEqual(try imported.entry(for: importedIDs[2])?.kind, .image)
        try expectEqual(try imported.entry(for: importedIDs[2])?.isPinned, true)
        for (id, date) in zip(importedIDs, [dates[0]] + otherDates) {
            try expectEqual(try imported.entry(for: id)?.createdAt, date)
        }
        try expectEqual(try imported.importPasteNowExportSummary(from: export), result)
        try expectEqual(try imported.entries().count, 5)

        let folder = directory.appendingPathComponent("Occupied export destination", isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: false)
        let sentinel = folder.appendingPathComponent("existing-data")
        let existing = Data("Keep the existing destination".utf8)
        try existing.write(to: sentinel)
        try expectError { _ = try store.exportPasteNow(to: folder) }
        try expectEqual(try Data(contentsOf: sentinel), existing)
        try expectError { _ = try store.exportPasteNow(to: url) }
        try expectEqual(try store.payload(for: ids[0]), drafts[0].payload)
        try expectEqual(try store.usageStatistics(), HistoryUsageStatistics(pastes: 1))
    }

    private func testScopedPasteNowExport(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let file = directory.appendingPathComponent("selection.json")
        let selected = try store.createList(name: "Selected", sortMode: .manual)
        let other = try store.createList(name: "Other")
        let smart = try store.createList(name: "Today", rule: DefaultSmartList.today.rule)
        let ids = try store.recordBatch(["shared", "member", "pin", "other", "pending", "unfiled"].map {
            plain($0, source: "com.example.\($0)")
        })
        try store.setMembership(true, entryIDs: [ids[0], ids[1], ids[4]], listID: selected)
        try store.setMembership(true, entryIDs: [ids[0], ids[3]], listID: other)
        try store.setPinned(true, entryIDs: [ids[0], ids[2], ids[4]])
        try store.stageDeletion([ids[4]])
        let exclusions = PasteNowExclusions(
            applications: [.init(appBundleID: "com.example.private", enabled: true)],
            content: [.init(kind: .textContains, pattern: "private", enabled: true, isCaseSensitive: false)]
        )
        func check(_ result: PasteNowExportSummary, list: String, texts: Set<String>) throws {
            let json = try unwrap(JSONSerialization.jsonObject(with: Data(contentsOf: file)) as? [String: Any])
            let lists = try unwrap(json["lists"] as? [[String: Any]])
            let items = try unwrap(json["items"] as? [[String: Any]])
            let apps = try unwrap(json["applications"] as? [[String: Any]])
            try expectEqual(lists.count, 1)
            try expectEqual(lists.first?["name"] as? String, list)
            try expectEqual(lists.first?["listType"] as? Int, 0)
            try expectEqual(items.count, texts.count)
            try expect(items.allSatisfy { $0["listName"] as? String == list })
            try expectEqual(Set(items.compactMap { $0["text"] as? String }), texts)
            let sources = Set(texts.map { "com.example.\($0)" })
            try expectEqual(Set(items.compactMap { $0["appBundleID"] as? String }), sources)
            try expectEqual(Set(apps.compactMap { $0["bundleID"] as? String }), sources)
            try expectEqual((json["excludeRules"] as? [Any])?.count, 0)
            try expectEqual((json["contentExcludeRules"] as? [Any])?.count, 0)
            try expectEqual(result.recordCount, texts.count)
            try expectEqual(result.pinnedClipCount, list == "📌" ? texts.count : 0)
            try expectEqual(result.additionalMembershipCount, 0)
            try expectEqual(result.applicationRuleCount + result.contentRuleCount, 0)
        }
        try check(store.exportPasteNow(to: file, exclusions: exclusions, scope: .list(selected)),
                  list: "Selected", texts: ["shared", "member"])
        try check(store.exportPasteNow(to: file, exclusions: exclusions, scope: .pinned),
                  list: "📌", texts: ["shared", "pin"])
        let all = try store.exportPasteNow(to: file, exclusions: exclusions, scope: .all)
        try expectEqual(all.recordCount, 7)
        try expectEqual(all.applicationRuleCount + all.contentRuleCount, 2)
        try expectEqual(try store.exportPasteNow(to: file, exclusions: exclusions), all)

        try store.deleteList(other)
        let previous = try Data(contentsOf: file)
        for id in [other, smart] {
            try expectError { _ = try store.exportPasteNow(to: file, exclusions: exclusions, scope: .list(id)) }
            try expectEqual(try Data(contentsOf: file), previous)
        }
    }

    private func testPasteNowExportExclusions(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let clip = plain("Synthetic history remains intact when exporting exclusion rules")
        let clipID = try unwrap(store.recordCaptured([clip]).first)
        let preferredID = try unwrap(UUID(uuidString: "0C782230-9433-4039-BBF7-5FC80159E6A3"))
        let expression = #"(?m)^restricted\s+line$"#
        let apps: [PasteNowExclusions.Application] = [
            .init(appBundleID: "com.example.PrivateWriter", enabled: true),
            .init(appBundleID: "com.example.DisabledWriter", enabled: false),
        ]
        let content: [PasteNowExclusions.Content] = [
            .init(id: preferredID, kind: .textRegex, pattern: expression, name: "Ligne privée",
                  enabled: false, isCaseSensitive: true, presetID: "native-text"),
            .init(kind: .fileNamePattern, pattern: "*.env", enabled: true, isCaseSensitive: false),
            .init(kind: .pasteboardType, pattern: "public.image", enabled: true, isCaseSensitive: true),
        ]
        let rules = PasteNowExclusions(applications: apps, content: content, skippedCount: 4)
        let transferable = PasteNowExclusions(applications: apps, content: content)
        let expectedApps: [[String: Any]] = [
            ["appBundleID": "com.example.PrivateWriter", "enabled": true],
            ["appBundleID": "com.example.DisabledWriter", "enabled": false],
        ]
        let expectedContent: [[String: Any]] = [
            ["id": preferredID.uuidString, "kind": "textRegex", "pattern": expression, "name": "Ligne privée",
             "enabled": false, "isCaseSensitive": true, "presetID": "native-text"],
            ["kind": "fileNamePattern", "pattern": "*.env", "enabled": true, "isCaseSensitive": false],
            ["kind": "pasteboardType", "pattern": "public.image", "enabled": true, "isCaseSensitive": true],
        ]

        func envelope(at url: URL) throws -> [String: Any] {
            try unwrap(JSONSerialization.jsonObject(with: Data(contentsOf: url)) as? [String: Any])
        }

        let original = directory.appendingPathComponent("No-Exclusions.json")
        let baseline = try store.exportPasteNow(to: original)
        try expectEqual(baseline.recordCount, 1)
        try expectEqual(baseline.applicationRuleCount, 0)
        try expectEqual(baseline.contentRuleCount, 0)
        try expectEqual(baseline.skippedExclusionRuleCount, 0)
        var expectedEnvelope = try envelope(at: original)
        try expectEqual((expectedEnvelope["excludeRules"] as? [Any])?.count, 0)
        try expectEqual((expectedEnvelope["contentExcludeRules"] as? [Any])?.count, 0)
        expectedEnvelope["excludeRules"] = expectedApps
        expectedEnvelope["contentExcludeRules"] = expectedContent

        let combined = directory.appendingPathComponent("Clips-And-Exclusions.json")
        let included = try store.exportPasteNow(to: combined, exclusions: rules)
        try expectEqual(included.recordCount, baseline.recordCount)
        try expectEqual(included.splitClipCount, baseline.splitClipCount)
        try expectEqual(included.additionalMembershipCount, baseline.additionalMembershipCount)
        try expectEqual(included.smartListCount, baseline.smartListCount)
        try expectEqual(included.skippedSmartListCount, baseline.skippedSmartListCount)
        try expectEqual(included.skippedClipCount, baseline.skippedClipCount)
        try expectEqual(included.pinnedClipCount, baseline.pinnedClipCount)
        try expectEqual(included.applicationRuleCount, apps.count)
        try expectEqual(included.contentRuleCount, content.count)
        try expectEqual(included.skippedExclusionRuleCount, 4)
        try expectEqual(try NSDictionary(dictionary: envelope(at: combined)), NSDictionary(dictionary: expectedEnvelope))
        try expectEqual(try store.payload(for: clipID), clip.payload)
        try expectEqual(try store.usageStatistics(), HistoryUsageStatistics(newClips: 1))

        let importer = try HistoryStore(url: directory.appendingPathComponent("imported.sqlite"))
        let combinedResult = try importer.importPasteNowExportSummary(from: combined)
        try expectEqual(combinedResult.clipCount, 1)
        try expectEqual(combinedResult.exclusions, transferable)

        let empty = try HistoryStore(url: directory.appendingPathComponent("empty.sqlite"))
        let rulesOnly = directory.appendingPathComponent("Exclusions-Only.json")
        let exportedRules = try empty.exportPasteNow(to: rulesOnly, exclusions: rules)
        try expectEqual(exportedRules.recordCount, 0)
        try expectEqual(exportedRules.applicationRuleCount, apps.count)
        try expectEqual(exportedRules.contentRuleCount, content.count)
        try expectEqual(exportedRules.skippedExclusionRuleCount, 4)
        let destination = try HistoryStore(url: directory.appendingPathComponent("rules-import.sqlite"))
        let rulesResult = try destination.importPasteNowExportSummary(from: rulesOnly)
        try expectEqual(rulesResult.clipCount, 0)
        try expectEqual(rulesResult.exclusions, transferable)
        try expectEqual(try destination.lists(), [])
        try expectEqual(try destination.entries(), [])

        let limit = 512
        let appCandidates = (0...limit).map {
            PasteNowExclusions.Application(appBundleID: "com.example.exported-rule-\($0)", enabled: true)
        }
        let contentCandidates = (0...limit).map {
            PasteNowExclusions.Content(kind: .textPrefix, pattern: "Synthetic pattern \($0)", enabled: true, isCaseSensitive: false)
        }
        let longValue = String(repeating: "é", count: 513)
        let invalidApps: [PasteNowExclusions.Application] = [
            .init(appBundleID: "", enabled: true), .init(appBundleID: longValue, enabled: false),
        ]
        let invalidContent: [PasteNowExclusions.Content] = [
            .init(kind: .textRegex, pattern: "", enabled: true, isCaseSensitive: false),
            .init(kind: .textContains, pattern: longValue, enabled: false, isCaseSensitive: false),
            .init(kind: .textContains, pattern: "Synthetic name", name: longValue, enabled: true, isCaseSensitive: true),
            .init(kind: .textContains, pattern: "Synthetic preset", enabled: true, isCaseSensitive: true, presetID: longValue),
        ]
        let oversized = PasteNowExclusions(applications: invalidApps + appCandidates, content: invalidContent + contentCandidates,
                                          skippedCount: 2)
        let limited = try empty.exportPasteNow(to: rulesOnly, exclusions: oversized)
        try expectEqual(limited.applicationRuleCount, limit)
        try expectEqual(limited.contentRuleCount, limit)
        try expectEqual(limited.skippedExclusionRuleCount, 10)
        let bounded = try destination.importPasteNowExportSummary(from: rulesOnly).exclusions
        try expectEqual(bounded, PasteNowExclusions(applications: Array(appCandidates.prefix(limit)),
                                                   content: Array(contentCandidates.prefix(limit))))
    }

    private func testArchiveDuplicateSourceWithCustomTitle(_ directory: URL) throws {
        let local = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let incoming = try HistoryStore(url: directory.appendingPathComponent("incoming.sqlite"))
        let payload = plain("Duplicate payload").payload
        let older = Date.now.addingTimeInterval(-60)
        let newer = older.addingTimeInterval(30)
        let id = try local.record(ClipDraft(kind: .text, title: "Old automatic title", text: "Duplicate payload",
                                            sourceApp: "Original Editor", sourceBundleID: "com.example.original",
                                            payload: payload, createdAt: older))
        let companion = try local.record(plain("Another saved clip"))
        try local.rename(id, title: "Keep this title")
        try local.setPinned(true, id: id)
        let group = try local.createList(name: "Saved")
        try local.setMembership(true, entryIDs: [id, companion], listID: group)
        try local.reorderMemberships([id, companion], listID: group)
        try local.reorderMemberships([companion, id], listID: group)

        _ = try incoming.record(ClipDraft(kind: .text, title: "Incoming automatic title", text: "Duplicate payload",
                                        sourceApp: "Latest Editor", sourceBundleID: "com.example.latest",
                                        payload: payload, createdAt: newer))
        let archive = directory.appendingPathComponent("incoming.ocarchive")
        try incoming.exportArchive(to: archive)
        try local.importArchive(from: archive)
        try local.importArchive(from: archive)

        let merged = try unwrap(local.entry(for: id))
        try expectEqual(merged.title, "Keep this title")
        try expect(merged.hasCustomTitle)
        try expect(merged.isPinned)
        try expectEqual(merged.sourceBundleID, "com.example.latest")
        try expect(abs(merged.createdAt.timeIntervalSince(newer)) < 0.000_001)
        try expectEqual(try local.payload(for: id), payload)
        try expectEqual(try local.entries(search: "Keep this title com.example.latest").map(\.id), [id])
        try expect(try local.entries(search: "com.example.original").isEmpty)
        try expect(try local.entries(search: "Incoming automatic title").isEmpty)
        try expectEqual(try local.entries(listID: group).map(\.id), [companion, id])
        try expectEqual(try local.entries().count, 2)

        let secondText = "Exact duplicate with an older archived title"
        let exactBody = "Local PasteNow text differs from the payload"
        let latestSource = "com.example.newer-local"
        let nativeExport = directory.appendingPathComponent("PasteNow-Export-Duplicate.json")
        let item: [String: Any] = [
            "checksum": "newer-local-duplicate", "baseUniformType": "public.text",
            "timestamp": newer.timeIntervalSinceReferenceDate, "appBundleID": latestSource, "text": exactBody,
            "pasteItemDataStructArray": [["type": "public.utf8-plain-text", "data": Data(secondText.utf8).base64EncodedString()]]
        ]
        let export: [String: Any] = ["items": [item], "lists": [], "excludeRules": [],
                                      "applications": [["name": "Newer local source", "bundleID": latestSource]]]
        try JSONSerialization.data(withJSONObject: export).write(to: nativeExport)
        try expectEqual(try local.importPasteNowExport(from: nativeExport), 1)
        let automatic = try unwrap(local.entries(search: exactBody).first)
        try expect(!automatic.hasCustomTitle)
        let exactRule = SmartListRule(matchMode: .all, conditions: [.pasteNowContainsText(exactBody)])
        let exactList = try local.createList(name: "Exact native text", rule: exactRule)
        try expectEqual(try local.entries(listID: exactList).map(\.id), [automatic.id])

        let olderStore = try HistoryStore(url: directory.appendingPathComponent("older-title.sqlite"))
        let olderID = try olderStore.record(plain(secondText, date: older, source: "com.example.older-archive"))
        try olderStore.rename(olderID, title: "Older archived title")
        let olderArchive = directory.appendingPathComponent("older-title.ocarchive")
        try olderStore.exportArchive(to: olderArchive)

        let invalidTitleArchive = directory.appendingPathComponent("invalid-older-title.ocarchive")
        try FileManager.default.copyItem(at: olderArchive, to: invalidTitleArchive)
        do {
            let fixture = try openFixtureConnection(invalidTitleArchive)
            defer { sqlite3_close(fixture) }
            try fixtureSQL(fixture, "UPDATE clips SET title = '   '")
        }
        do {
            try local.importArchive(from: invalidTitleArchive)
            throw CheckFailure(reason: "Archive accepted a blank custom title for an existing clip")
        } catch HistoryStoreError.invalidClipTitle {
            try expectEqual(try local.entry(for: automatic.id), automatic)
        }
        try local.importArchive(from: olderArchive)
        try local.importArchive(from: olderArchive)

        let recovered = try unwrap(local.entry(for: automatic.id))
        try expect(recovered.hasCustomTitle)
        try expectEqual(recovered.title, "Older archived title")
        try expectEqual(recovered.createdAt, automatic.createdAt)
        try expectEqual(recovered.sourceApp, automatic.sourceApp)
        try expectEqual(recovered.sourceBundleID, latestSource)
        try expectEqual(try local.entries(search: "Older archived title \(latestSource)").map(\.id), [automatic.id])
        try expect(try local.entries(search: "com.example.older-archive").isEmpty)
        try expectEqual(try local.entries(listID: exactList).map(\.id), [automatic.id])
        try expectEqual(try local.payload(for: automatic.id), plain(secondText).payload)
        try expectEqual(try local.entries().count, 3)
    }

    private func testArchiveCounts(_ directory: URL) throws {
        let source = try HistoryStore(url: directory.appendingPathComponent("source.sqlite"))
        let url = directory.appendingPathComponent("destination.sqlite")
        let destination = try HistoryStore(url: url)
        let archive = directory.appendingPathComponent("counts.ocarchive")
        try expectEqual(try source.exportArchive(to: archive), 0)
        try expectEqual(try destination.importArchive(from: archive).clipCount, 0)

        let duplicate = plain("Restore existing clip")
        let pending = try destination.record(duplicate)
        try destination.stageDeletion([pending])
        let saved = try source.record(duplicate)
        let list = try source.createList(name: "Saved")
        try source.setMembership(true, entryID: saved, listID: list)
        _ = try source.record(plain("Unfiled clip"))
        try expectEqual(try source.exportArchive(to: archive), 2)

        // Fail after both payloads were processed. The restored deletion and new clip must roll back together.
        let raw = try openFixtureConnection(url)
        defer { sqlite3_close(raw) }
        try fixtureSQL(raw, """
            CREATE TRIGGER reject_import BEFORE INSERT ON memberships
            BEGIN SELECT RAISE(ABORT, 'fixture rejected membership'); END
            """)
        try expectError { try destination.importArchive(from: archive) }
        try expectEqual(try destination.pendingDeletionBatch().deletedIDs, [pending])
        try expectEqual(try destination.countEntries(), 0)
        try fixtureSQL(raw, "DROP TRIGGER reject_import")

        let result = try destination.importArchive(from: archive)
        try expectEqual(result.clipCount, 2)
        try expectEqual(result.addedCount, 1)
        try expectEqual(result.mergedCount, 1)
        try expectEqual(try destination.countEntries(), 2)
        try expect(try destination.pendingDeletionBatch().deletedIDs.isEmpty)
        try destination.prune(maxCount: 0)
        try expectEqual(try destination.entries().map(\.id), [pending])
    }

    private func testArchiveRoundTripAndIdempotentImport(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let snippet = "Archive " + String(repeating: "abc ", count: 2_000) + "retainedToken"
        let saved = try store.record(plain(snippet))
        let another = try store.record(plain("Other member"))
        let manual = try store.createList(name: "Work")
        let smartRule = SmartListRule(search: "retainedToken", kinds: [.text], maxAgeDays: 30)
        _ = try store.createList(name: "Search", rule: smartRule)
        try store.setPinned(true, id: saved)
        try store.rename(saved, title: "Pinned note")
        try store.setMembership(true, entryID: saved, listID: manual)
        try store.setMembership(true, entryID: another, listID: manual)
        try store.reorderMemberships([saved, another], listID: manual)
        let archive = directory.appendingPathComponent("backup.openclipboard")
        try Data("Previous backup".utf8).write(to: archive)
        try FileManager.default.setAttributes([.posixPermissions: 0o644], ofItemAtPath: archive.path)
        try store.exportArchive(to: archive)
        let attributes = try FileManager.default.attributesOfItem(atPath: archive.path)
        try expectEqual((attributes[.posixPermissions] as? NSNumber)?.intValue, 0o600)
        try expectError { try store.exportArchive(to: directory.appendingPathComponent("history.sqlite")) }
        let imported = try HistoryStore(url: directory.appendingPathComponent("imported.sqlite"))
        _ = try imported.record(plain(snippet, date: .distantPast))
        let initial = try imported.importArchive(from: archive)
        try expectEqual(initial.addedCount, 1)
        try expectEqual(initial.mergedCount, 1)
        let repeated = try imported.importArchive(from: archive)
        try expectEqual(repeated.addedCount, 0)
        try expectEqual(repeated.mergedCount, 2)
        let invalid = directory.appendingPathComponent("invalid.ocarchive")
        try Data("Invalid archive".utf8).write(to: invalid)
        try expectError { try imported.importArchive(from: invalid) }
        let results = try imported.entries()
        try expectEqual(results.count, 2)
        try expectEqual(results.first?.title, "Pinned note")
        try expectEqual(try imported.entries(search: "retainedToken").first?.id, results.first?.id)
        let lists = try imported.lists()
        try expectEqual(lists.map(\.name), ["Work", "Search"])
        try expectEqual(lists.last?.rule, smartRule)
        try expectEqual(try imported.entries(listID: lists.first?.id).map(\.title), ["Pinned note", "Other member"])
        try expectEqual(try imported.entries(listID: lists.last?.id).map(\.title), ["Pinned note"])
        try expectEqual(try imported.payload(for: try unwrap(results.first?.id)), plain(snippet).payload)
    }
}
