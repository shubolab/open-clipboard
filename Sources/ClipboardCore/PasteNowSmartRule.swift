import Foundation

struct PasteNowSmartRule: Decodable {
    private static let maximumEncodedBytes = 64 * 1_024

    private enum Composition: Int, Decodable {
        case any = 0
        case all = 1
    }

    private let ruleName: String
    private let composeType: Composition
    private let predicateTypes: [Predicate]

    static func decode(_ data: Data?) -> SmartListRule? {
        guard let data, data.count <= maximumEncodedBytes,
              let decoded = try? JSONDecoder().decode(Self.self, from: data),
              !decoded.predicateTypes.isEmpty,
              decoded.predicateTypes.count <= SmartListRule.maximumConditions else { return nil }
        let conditions = decoded.predicateTypes.map(\.condition)
        let rule = SmartListRule(matchMode: decoded.composeType == .all ? .all : .any, conditions: conditions)
        // Never drop a single unsupported predicate from a compound rule.
        return rule.conditions.count == conditions.count ? rule : nil
    }

    static func encode(_ rule: SmartListRule, name: String) throws -> Data? {
        guard !rule.conditions.isEmpty, name.utf8.count <= maximumEncodedBytes else { return nil }
        var composition: Composition = rule.matchMode == .all ? .all : .any
        var predicates: [[String: Any]] = []
        for condition in rule.conditions {
            let remaining = SmartListRule.maximumConditions - predicates.count
            guard remaining > 0 else { return nil }
            switch condition {
            case .sourceApps(let identifiers):
                guard identifiers.count <= remaining,
                      identifiers.allSatisfy({ !$0.isEmpty && $0.utf8.count <= 512 }) else { return nil }
                if identifiers.count > 1 {
                    // Multiple apps form an OR group, which can be flattened only at an OR root.
                    guard composition == .any || rule.conditions.count == 1 else { return nil }
                    composition = .any
                }
                predicates.append(contentsOf: identifiers.map { ["appBundleID": $0] })
            case .pasteNowCreationDate(.dynamicDate(let period)):
                predicates.append(["creationDate": ["dynamicDate": period.rawValue]])
            case .pasteNowCreationDate(.staticDate(let date)):
                predicates.append(["creationDate": ["staticDate": date.timeIntervalSinceReferenceDate]])
            case .pasteNowContainsText(let value):
                predicates.append(["containText": value])
            case .pasteNowFileExtension(let value):
                predicates.append(["fileExtension": value])
            case .pasteNowUniformType(let value):
                predicates.append(["uniformType": value])
            default:
                return nil
            }
        }
        let data = try JSONSerialization.data(withJSONObject: [
            "ruleName": name, "composeType": composition.rawValue, "predicateTypes": predicates,
        ], options: [.sortedKeys])
        return data.count <= maximumEncodedBytes ? data : nil
    }

    private struct Predicate: Decodable {
        let condition: SmartListRule.Condition

        init(from decoder: Decoder) throws {
            let container = try decoder.container(keyedBy: Key.self)
            guard container.allKeys.count == 1, let key = container.allKeys.first else { throw InvalidRule() }
            switch key.stringValue {
            case "appBundleID":
                let id = try container.decode(String.self, forKey: key)
                guard !id.isEmpty, id.utf8.count <= 512 else { throw InvalidRule() }
                condition = .sourceApps([id])
            case "creationDate":
                let date = try container.nestedContainer(keyedBy: Key.self, forKey: key)
                guard date.allKeys.count == 1, let dateKey = date.allKeys.first else { throw InvalidRule() }
                switch dateKey.stringValue {
                case "dynamicDate":
                    condition = .pasteNowCreationDate(.dynamicDate(try date.decode(SmartListRule.CalendarPeriod.self, forKey: dateKey)))
                case "staticDate":
                    condition = .pasteNowCreationDate(.staticDate(try date.decode(Date.self, forKey: dateKey)))
                default: throw InvalidRule()
                }
            case "containText":
                condition = .pasteNowContainsText(try container.decode(String.self, forKey: key))
            case "fileExtension":
                condition = .pasteNowFileExtension(try container.decode(String.self, forKey: key))
            case "uniformType":
                condition = .pasteNowUniformType(try container.decode(String.self, forKey: key))
            default: throw InvalidRule()
            }
        }
    }

    private struct Key: CodingKey {
        let stringValue: String
        let intValue: Int? = nil

        init(stringValue: String) { self.stringValue = stringValue }
        init?(intValue: Int) { return nil }
    }

    private struct InvalidRule: Error {}
}
