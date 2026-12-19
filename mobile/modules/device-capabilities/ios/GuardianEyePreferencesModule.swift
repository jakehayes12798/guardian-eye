import CryptoKit
import ExpoModulesCore
import Foundation

public final class GuardianEyePreferencesModule: Module {
  public func definition() -> ModuleDefinition {
    Name("GuardianEyeCapabilities")

    AsyncFunction("getHomePin") { (member: String, household: Bool) -> String? in
      UserDefaults.standard.string(forKey: self.pinKey(member, household: household))
    }

    AsyncFunction("setHomePin") { (member: String, household: Bool, tool: String) in
      guard tool.count <= 80,
            tool.range(of: "^[a-z_]*\\z", options: .regularExpression) != nil else {
        throw PinError.invalidCard
      }
      let key = self.pinKey(member, household: household)
      if tool.isEmpty {
        UserDefaults.standard.removeObject(forKey: key)
      } else {
        UserDefaults.standard.set(tool, forKey: key)
      }
    }
  }

  private func pinKey(_ member: String, household: Bool) -> String {
    let namespace = SHA256.hash(data: Data(member.utf8))
      .map { String(format: "%02x", $0) }.joined()
    return "guardianeye.dashboard.\(namespace).\(household)"
  }
}

private enum PinError: LocalizedError {
  case invalidCard

  var errorDescription: String? {
    "The Home card identifier is invalid. Reopen Home and choose an available card."
  }
}
