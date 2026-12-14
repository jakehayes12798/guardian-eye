package app.guardianeye.capabilities

import android.app.NotificationManager
import androidx.health.connect.client.HealthConnectClient
import expo.modules.kotlin.exception.Exceptions
import expo.modules.kotlin.modules.Module
import expo.modules.kotlin.modules.ModuleDefinition

/** Inspect OS readiness only. Do not query health records, app activity or device identifiers. */
class DeviceCapabilitiesModule : Module() {
  override fun definition() = ModuleDefinition {
    Name("GuardianEyeCapabilities")

    AsyncFunction("inspect") {
      val context = appContext.reactContext ?: throw Exceptions.ReactContextLost()
      val health = when (HealthConnectClient.getSdkStatus(context)) {
        HealthConnectClient.SDK_AVAILABLE -> "available"
        HealthConnectClient.SDK_UNAVAILABLE_PROVIDER_UPDATE_REQUIRED -> "update"
        else -> "unavailable"
      }
      val notifications = context.getSystemService(NotificationManager::class.java)
      mapOf(
        "health" to health,
        "notifications" to (notifications?.areNotificationsEnabled() == true)
      )
    }
  }
}
