import Foundation

func uiText(_ english: String, _ arguments: CVarArg...) -> String {
    let format = Bundle.main.localizedString(forKey: english, value: english, table: nil)
    return arguments.isEmpty ? format : String(format: format, locale: .current, arguments: arguments)
}
