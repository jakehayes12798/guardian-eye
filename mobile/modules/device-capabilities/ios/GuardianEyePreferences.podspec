Pod::Spec.new do |s|
  s.name = 'GuardianEyePreferences'
  s.version = '0.1.0'
  s.summary = 'Stores member-scoped GuardianEye Home ordering preferences.'
  s.homepage = 'https://github.com/jakehayes12798/guardian-eye'
  s.license = { :type => 'MIT' }
  s.author = 'GuardianEye'
  s.source = { :git => 'https://github.com/jakehayes12798/guardian-eye.git' }
  s.platform = :ios, '16.4'
  s.swift_version = '5.9'
  s.static_framework = true
  s.source_files = '*.swift'
  s.resource_bundles = { 'GuardianEyePreferencesPrivacy' => ['PrivacyInfo.xcprivacy'] }
  s.dependency 'ExpoModulesCore'
end
