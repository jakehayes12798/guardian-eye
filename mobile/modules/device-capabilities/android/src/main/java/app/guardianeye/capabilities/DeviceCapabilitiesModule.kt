package app.guardianeye.capabilities

import android.app.NotificationManager
import android.content.Context
import java.security.MessageDigest
import androidx.health.connect.client.HealthConnectClient
import expo.modules.kotlin.exception.Exceptions
import expo.modules.kotlin.modules.Module
import expo.modules.kotlin.modules.ModuleDefinition

/** Inspect OS readiness only. Do not query health records, app activity or device identifiers. */
class DeviceCapabilitiesModule : Module() {
  override fun definition() = ModuleDefinition {
    Name("GuardianEyeCapabilities")

    AsyncFunction("getHomePin") { member: String, household: Boolean ->
      val context = appContext.reactContext ?: throw Exceptions.ReactContextLost()
      context.getSharedPreferences("guardianeye_dashboard", Context.MODE_PRIVATE)
        .getString(pinKey(member, household), null)
    }

    AsyncFunction("setHomePin") { member: String, household: Boolean, tool: String ->
      val context = appContext.reactContext ?: throw Exceptions.ReactContextLost()
      require(tool.length <= 80 && tool.matches(Regex("[a-z_]*"))) {
        "The Home card identifier is invalid. Reopen Home and choose an available card."
      }
      val preferences = context.getSharedPreferences("guardianeye_dashboard", Context.MODE_PRIVATE)
      val key = pinKey(member, household)
      val editor = preferences.edit()
      if (tool.isEmpty()) editor.remove(key) else editor.putString(key, tool)
      check(editor.commit()) { "The Home pin preference could not be saved. Check device storage and try again." }
    }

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

  private fun pinKey(member: String, household: Boolean): String {
    val namespace = MessageDigest.getInstance("SHA-256").digest(member.toByteArray(Charsets.UTF_8))
      .joinToString("") { "%02x".format(it) }
    return "$namespace:$household"
  }
}
