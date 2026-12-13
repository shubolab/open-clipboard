import ServiceManagement

struct LoginItemControlState {
    let isOn: Bool
    let isEnabled: Bool
    let requiresApproval: Bool

    init(mainAppStatus: SMAppService.Status, recoveryState: BackgroundRecovery.State?) {
        let recoveryIsEnabled = recoveryState == .enabled
        let recoveryNeedsApproval = recoveryState == .requiresApproval
        let mainAppIsEnabled = mainAppStatus == .enabled
        let mainAppNeedsApproval = mainAppStatus == .requiresApproval
        let recoveryManagesLogin = recoveryIsEnabled || recoveryNeedsApproval

        isEnabled = !recoveryManagesLogin
        isOn = recoveryManagesLogin || mainAppIsEnabled || mainAppNeedsApproval
        requiresApproval = !recoveryIsEnabled && !mainAppIsEnabled && (recoveryNeedsApproval || mainAppNeedsApproval)
    }

    @MainActor
    static func current(recoveryState: BackgroundRecovery.State?) -> Self {
        Self(mainAppStatus: SMAppService.mainApp.status, recoveryState: recoveryState)
    }

    @MainActor
    static func setEnabled(_ enabled: Bool, recoveryState: BackgroundRecovery.State?) throws {
        let service = SMAppService.mainApp
        let state = Self(mainAppStatus: service.status, recoveryState: recoveryState)
        guard state.isEnabled, state.isOn != enabled else { return }
        if enabled {
            do {
                try service.register()
            } catch {
                guard service.status == .requiresApproval else { throw error }
            }
        } else {
            try service.unregister()
        }
    }
}
