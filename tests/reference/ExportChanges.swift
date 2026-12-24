import Foundation

// Completely fictional workbook rows for the 2026-12 change rules: kinds, 「全」,
// room changes, periods up to the 12th, list rows and kept previous results.
private let headers = ["学 年", "学科・クラス", "月日", "時限", "変更前", "変更後", "教員", "教室", "変更内容", "備考", "変更理由", "更新日"]
private func row(_ grade: String, _ cls: String, _ date: String, _ period: String, _ before: String, _ after: String,
                 _ teacher: String, _ room: String, _ kind: String, _ note: String = "", _ reason: String = "", _ updated: String = "") -> [String] {
    [grade, cls, date, period, before, after, teacher, room, kind, note, reason, updated]
}
private func optional(_ value: Any?) -> Any { value ?? NSNull() }
private func scope(_ value: ChangeUnresolvedTargets.Scope?) -> Any {
    guard let value else { return NSNull() }
    return ["schoolYear": value.schoolYear, "grades": value.grades, "reason": value.reason.rawValue, "label": value.label] as [String: Any]
}
private let mapping = try! JSONDecoder().decode(MappingRules.self, from: Data(#"{"subjects":[],"teachers":[],"rooms":[],"teacherContexts":[]}"#.utf8))

private func detail(_ row: ScheduleChange) -> [String: Any] {
    let names = mapping.presenting(row)
    var result = changeJSON(row)
    result["kind"] = TimetableDisplayText.changeKind(row)
    result["displayPeriod"] = TimetableDisplayText.changePeriod(row)
    result["detailPeriods"] = optional(row.detailPeriods)
    result["notificationPeriod"] = ScheduleChange.notificationPeriod(row.period)
    result["displayedNote"] = row.displayedNote
    result["reason"] = optional(row.reason)
    result["sourceRow"] = optional(row.sourceRow)
    result["sourceClasses"] = row.sourceClasses
    result["hasMultipleTargets"] = row.hasMultipleTargets
    result["pending"] = scope(row.allTargets?.pending)
    result["occurrence"] = optional(row.notificationOccurrence)
    result["retained"] = row.retainedFrom != nil
    result["names"] = [names.before.subject, names.before.teacher, names.before.room, names.after.subject, names.after.teacher, names.after.room]
    return result
}

private func listRows(_ records: [ScheduleChange], _ schedule: TimetableDaySchedule) -> [[String: Any]] {
    func comparison(_ change: ScheduleChange) -> ChangeComparison {
        var candidates: [Int: [ChangeBaseCandidate]] = [:]
        if let day = SchoolDate(iso8601: change.change_date) {
            for period in change.detailPeriods ?? [] {
                let slot = schedule.sourceIndex.slot(on: day, period: period, className: change.displayClassName, includesChanges: false)
                candidates[period] = slot.baseLessons.map { ChangeBaseCandidate(names: $0.names, source: .regular) }
            }
        }
        return ChangeComparison(change: change, names: mapping.presenting(change), candidates: candidates)
    }
    return ChangeListRow.rows(records, comparison: comparison).map { item in
        let parts = item.combinedParts ?? comparison(item.group[0]).summaryParts
        return ["classes": item.group.map(\.displayClassName), "combined": item.cancelled != nil, "notes": item.notes,
                "text": ChangeComparison.text(parts), "emphasized": parts.filter(\.emphasized).map(\.text)]
    }
}

func exportChangeCases() throws -> [[String: Any]] {
    let sources: [(id: String, year: Int, rows: [[String]])] = [
        ("kinds", 2026, [
            row("2", "CN", "4/6", "1", "架空科目A", "", "", "", "休講", "架空の備考", "出張のため"),
            row("2", "CN", "4/6", "2", "", "架空科目B", "架空教員B", "架空室B", "補講", "補講"),
            row("2", "CN", "4/6", "3", "架空科目A", "架空科目B", "架空教員B", "", "変更"),
            row("2", "CN", "4/6", "4", "架空科目A", "架空科目A：架空室C", "", "", "教室変更"),
            row("2", "CN", "4/6", "5", "", "架空科目A（架空室C）", "", "", "教室変更"),
            row("2", "CN", "4/6", "6", "架空科目A", "架空科目A（架空教員A）（架空室C）", "", "", "教室変更"),
            row("2", "CN", "4/6", "7", "", "架空行事A", "", "", "-"),
            row("2", "CN", "4/6", "8", "架空科目A", "", "", "", "－", "-"),
            row("2", "CN", "4/6", "", "架空科目A", "架空科目B", "", "", "その他")]),
        ("combined", 2026, [
            row("2", "CN", "4/6", "1,2", "架空科目A", "", "", "", "休講", "備考A"),
            row("2", "CN", "4/6", "1~2", "", "架空科目B", "架空教員B", "", "補講", "備考B"),
            row("2", "ES", "4/6", "1", "架空科目A", "", "", "", "休講"),
            row("2", "ES", "4/6", "1", "", "架空科目A", "", "", "補講"),
            row("2", "IT", "4/6", "1,2", "架空科目A", "", "", "", "休講"),
            row("2", "IT", "4/6", "2", "", "架空科目B", "", "", "補講"),
            row("3", "CN", "4/6", "1", "", "", "", "", "休講"),
            row("3", "CN", "4/6", "1", "", "架空科目B", "", "", "補講"),
            row("4", "CN、ES", "4/6", "3", "架空科目A", "", "", "", "休講"),
            row("4", "CN、ES", "4/6", "3", "", "架空科目B", "", "", "補講")]),
        ("base-lesson", 2026, [
            row("2", "CN", "4/6", "1", "", "", "", "", "休講"),
            row("2", "CN", "4/6", "1", "", "架空科目B", "", "", "補講"),
            row("2", "CN", "4/6", "3", "", "架空科目B", "", "", "変更"),
            row("2", "CN", "4/6", "1,3", "", "架空室D", "", "架空室D", "教室変更")]),
        ("periods", 2026, ["9", "8~10", "12", "13", "1・3", "5、6", "2限", "3限目", "4時限", "1,1", "0", "放課後"].map {
            row("2", "CN", "4/6", $0, "架空科目A", "架空科目B", "", "", "変更") }),
        ("all", 2026, [
            row("1", "全", "4/6", "1", "架空科目A", "", "", "", "休講"),
            row("2〜5", "全", "4/6", "2", "架空科目A", "", "", "", "休講"),
            row("AI", "全", "4/6", "3", "架空科目A", "", "", "", "休講"),
            row("1〜5", "全", "4/6", "9", "架空科目A", "架空科目B", "", "", "変更")]),
        ("all-next-year", 2026, [
            row("1", "全", "2027/3/31", "1", "架空科目A", "", "", "", "休講"),
            row("1〜3", "全", "2027/4/6", "1", "架空科目A", "", "", "", "休講"),
            row("2", "CN", "2027/4/6", "1", "架空科目A", "", "", "", "休講")]),
        ("all-undefined", 2032, [row("2", "全", "4/6", "1", "架空科目A", "", "", "", "休講")]),
        ("repeated", 2026, [
            row("2", "CN", "4/6", "1", "架空科目A", "架空科目B", "", "", "変更"),
            row("2", "CN", "4/6", "1", "架空科目A", "架空科目B", "", "", "変更")])
    ]
    return try sources.map { source in
        let parsed = Date(timeIntervalSince1970: 0)
        let lessons = (1...5).flatMap { weekday in [1, 3].map { period in
            PDFLesson(className: "2_CN", weekday: weekday, period: period, names: .init(subject: "架空科目\(period)", teacher: "架空教員A", room: "架空室A"), sourceText: "架空原文A", page: 1) } }
        let timetable = PDFAnalysis(kind: .timetable, sourceDigest: "fictional", sourceName: "fictional.pdf", parsedAt: parsed,
            schoolYear: source.year, term: "前期", lessons: lessons, events: [], notices: [])
        let resolution = try ChangeNormalizer.resolve([headers] + source.rows, defaultYear: source.year)
        let changes = ChangeAnalysis(sourceDigest: "fictional", sourceName: "fictional.xlsx", defaultYear: source.year, parsedAt: parsed, records: resolution.records)
        let schedule = TimetableDaySchedule(timetable: timetable, changes: changes, events: nil, specials: [], includesChanges: true)
        return ["id": source.id, "defaultYear": source.year, "rows": [headers] + source.rows, "timetable": try encoded(timetable),
                "records": resolution.records.map(detail),
                "unresolved": resolution.unresolved.map { ["sourceRow": $0.sourceRow, "date": $0.date, "period": $0.period, "summary": $0.summary,
                    "confirmed": $0.confirmed, "scope": scope($0.scope)] as [String: Any] },
                "list": listRows(resolution.records, schedule)] as [String: Any]
    }
}
