// Test-process replacements only. No AVAudioEngine, input node, permission API or bundle metadata is used.
#import <Foundation/Foundation.h>
#import <AVFoundation/AVFoundation.h>
#import <AVFAudio/AVFAudio.h>
#include <stdatomic.h>

static dispatch_semaphore_t entered, releaseStart, polled;
static atomic_int outcome, firstStatus, stopped, removed, requests, startupBlocked;

@interface StartupInput : NSObject
- (AVAudioFormat *)outputFormatForBus:(NSUInteger)bus;
- (void)installTapOnBus:(NSUInteger)bus bufferSize:(AVAudioFrameCount)size format:(AVAudioFormat *)format block:(AVAudioNodeTapBlock)block;
- (void)removeTapOnBus:(NSUInteger)bus;
@end
@implementation StartupInput
- (AVAudioFormat *)outputFormatForBus:(NSUInteger)bus {
    return [[AVAudioFormat alloc] initStandardFormatWithSampleRate:48000 channels:1];
}
- (void)installTapOnBus:(NSUInteger)bus bufferSize:(AVAudioFrameCount)size format:(AVAudioFormat *)format block:(AVAudioNodeTapBlock)block { }
- (void)removeTapOnBus:(NSUInteger)bus { atomic_fetch_add(&removed, 1); }
@end

@interface StartupEngine : NSObject
@property (nonatomic, strong) StartupInput *inputNode;
- (BOOL)startAndReturnError:(NSError **)error;
- (void)stop;
@end
@implementation StartupEngine
- (instancetype)init { if ((self = [super init])) _inputNode = [StartupInput new]; return self; }
- (BOOL)startAndReturnError:(NSError **)error {
    atomic_store(&startupBlocked, 1);
    dispatch_semaphore_signal(entered);
    long timedOut = dispatch_semaphore_wait(releaseStart, dispatch_time(DISPATCH_TIME_NOW, 5 * NSEC_PER_SEC));
    atomic_store(&startupBlocked, 0);
    if (timedOut) return NO;
    return atomic_load(&outcome) != 0;
}
- (void)stop { atomic_fetch_add(&stopped, 1); }
@end

@interface StartupAuthorization : NSObject
+ (AVAuthorizationStatus)authorizationStatusForMediaType:(AVMediaType)media;
+ (void)requestAccessForMediaType:(AVMediaType)media completionHandler:(void (^)(BOOL))handler;
@end
@implementation StartupAuthorization
+ (AVAuthorizationStatus)authorizationStatusForMediaType:(AVMediaType)media { return AVAuthorizationStatusAuthorized; }
+ (void)requestAccessForMediaType:(AVMediaType)media completionHandler:(void (^)(BOOL))handler {
    atomic_fetch_add(&requests, 1); handler(NO);
}
@end

@interface StartupBundle : NSObject
+ (instancetype)mainBundle;
- (id)objectForInfoDictionaryKey:(NSString *)key;
@end
@implementation StartupBundle
+ (instancetype)mainBundle { return [StartupBundle new]; }
- (id)objectForInfoDictionaryKey:(NSString *)key { return @"Synthetic startup check; no device access"; }
@end

// Import framework declarations before substituting the four hardware/metadata boundaries.
// The production start/stop/status code itself is compiled unchanged.
#define AVAudioEngine StartupEngine
#define AVAudioInputNode StartupInput
#define AVCaptureDevice StartupAuthorization
#define NSBundle StartupBundle
#define nrtk_capture_new production_capture_new
#define nrtk_capture_status production_capture_status
#include NRTK_CAPTURE_SOURCE
#undef AVAudioEngine
#undef AVAudioInputNode
#undef AVCaptureDevice
#undef NSBundle
#undef nrtk_capture_new
#undef nrtk_capture_status

static NrtkCapture *lastCapture;
int nrtk_startup_fake_guard(void) { return 0x4e52544b; }
void nrtk_startup_prepare(int success) {
    lastCapture = nil;
    entered = dispatch_semaphore_create(0); releaseStart = dispatch_semaphore_create(0); polled = dispatch_semaphore_create(0);
    atomic_store(&outcome, success); atomic_store(&firstStatus, -1);
    atomic_store(&startupBlocked, 0);
    atomic_store(&stopped, 0); atomic_store(&removed, 0); atomic_store(&requests, 0);
}
void *nrtk_capture_new(void) {
    void *handle = production_capture_new(); lastCapture = (__bridge NrtkCapture *)handle; return handle;
}
int nrtk_capture_status(void *handle) {
    int status = production_capture_status(handle), unset = -1;
    if (atomic_load(&startupBlocked)) {
        atomic_compare_exchange_strong(&firstStatus, &unset, status);
        dispatch_semaphore_signal(polled);
    }
    return status;
}
int nrtk_startup_wait_entered(void) {
    return dispatch_semaphore_wait(entered, dispatch_time(DISPATCH_TIME_NOW, 5 * NSEC_PER_SEC)) == 0;
}
int nrtk_startup_wait_poll(void) {
    return dispatch_semaphore_wait(polled, dispatch_time(DISPATCH_TIME_NOW, 5 * NSEC_PER_SEC)) == 0;
}
int nrtk_startup_first_status(void) { return atomic_load(&firstStatus); }
void nrtk_startup_release(void) { dispatch_semaphore_signal(releaseStart); }
void nrtk_startup_flush(void) { if (lastCapture) dispatch_sync(lastCapture.queue, ^{}); }
int nrtk_startup_timer(void) {
    __block int armed = 0;
    if (lastCapture) dispatch_sync(lastCapture.queue, ^{ armed = lastCapture.timer != nil; });
    return armed;
}
int nrtk_startup_stopped(void) { return atomic_load(&stopped); }
int nrtk_startup_removed(void) { return atomic_load(&removed); }
int nrtk_startup_permission_requests(void) { return atomic_load(&requests); }
