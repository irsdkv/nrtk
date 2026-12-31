#import <AVFoundation/AVFoundation.h>
#import <AVFAudio/AVFAudio.h>
#import <Foundation/Foundation.h>
#include <math.h>

// The library has no load-time device work. Only nrtk_capture_start requests access.
enum { Pending, Recording, Ready, Failed, Cancelled, Processing };

static void Erase(NSMutableData *data) {
    if (data.length) memset(data.mutableBytes, 0, data.length);
    data.length = 0;
}

static NSMutableData *Convert(NSMutableData *mono, double rate, NSError **error) {
    AVAudioFrameCount count = (AVAudioFrameCount)(mono.length / sizeof(float));
    if (!count) return [NSMutableData data];
    AVAudioFormat *from = [[AVAudioFormat alloc] initStandardFormatWithSampleRate:rate channels:1];
    AVAudioFormat *to = [[AVAudioFormat alloc] initStandardFormatWithSampleRate:16000 channels:1];
    AVAudioPCMBuffer *input = [[AVAudioPCMBuffer alloc] initWithPCMFormat:from frameCapacity:count];
    input.frameLength = count;
    memcpy(input.floatChannelData[0], mono.bytes, mono.length);
    AVAudioConverter *converter = [[AVAudioConverter alloc] initFromFormat:from toFormat:to];
    if (!converter) { memset(input.floatChannelData[0], 0, mono.length); return nil; }
    NSMutableData *result = [NSMutableData data];
    __block BOOL supplied = NO;
    AVAudioPCMBuffer *output = [[AVAudioPCMBuffer alloc] initWithPCMFormat:to frameCapacity:4096];
    for (;;) {
        AVAudioConverterOutputStatus status = [converter convertToBuffer:output error:error
            withInputFromBlock:^AVAudioBuffer *(AVAudioPacketCount packets, AVAudioConverterInputStatus *state) {
                if (!supplied) { supplied = YES; *state = AVAudioConverterInputStatus_HaveData; return input; }
                *state = AVAudioConverterInputStatus_EndOfStream; return nil;
            }];
        if (status == AVAudioConverterOutputStatus_Error) { Erase(result); result = nil; break; }
        if (output.frameLength) [result appendBytes:output.floatChannelData[0] length:output.frameLength * sizeof(float)];
        if (status == AVAudioConverterOutputStatus_EndOfStream) break;
        if (status == AVAudioConverterOutputStatus_InputRanDry) break;
    }
    memset(input.floatChannelData[0], 0, mono.length);
    memset(output.floatChannelData[0], 0, output.frameCapacity * sizeof(float));
    return result;
}

@interface NrtkCapture : NSObject
@property (nonatomic, strong) NSLock *lock;
@property (nonatomic, strong) dispatch_queue_t queue;
@property (nonatomic, strong) dispatch_source_t timer;
@property (nonatomic, strong) AVAudioEngine *engine;
@property (nonatomic, strong) NSMutableData *audio;
@property (nonatomic, copy) NSString *message;
@property NSInteger state;
@property double rate, maximum, elapsed, started;
@property BOOL limited;
- (void)authorize;
- (void)startEngine;
- (void)consumeBuffer:(AVAudioPCMBuffer *)buffer;
- (void)finish;
- (void)stopEngine;
- (void)armLimit;
- (void)cancel;
@end

@implementation NrtkCapture
- (instancetype)init {
    if ((self = [super init])) {
        _lock = [NSLock new]; _queue = dispatch_queue_create("nrtk.voice.capture", DISPATCH_QUEUE_SERIAL);
        _audio = [NSMutableData data]; _message = @""; _state = Pending; _maximum = 120;
    }
    return self;
}
- (void)fail:(NSString *)message {
    [_lock lock];
    if (_state != Cancelled) { _state = Failed; _message = message; }
    Erase(_audio);
    [_lock unlock];
    [self stopEngine];
}
- (BOOL)isPending {
    [_lock lock]; BOOL pending = _state == Pending; [_lock unlock]; return pending;
}
- (void)authorize {
    if (![self isPending]) return;
    NSString *usage = [[NSBundle mainBundle] objectForInfoDictionaryKey:@"NSMicrophoneUsageDescription"];
    if (![usage isKindOfClass:[NSString class]] || !usage.length) {
        [self fail:@"В этой сборке не описан доступ к микрофону. Используйте готовую сборку приложения или введите текст вручную."]; return;
    }
    AVAuthorizationStatus permission = [AVCaptureDevice authorizationStatusForMediaType:AVMediaTypeAudio];
    if (permission == AVAuthorizationStatusAuthorized) { [self startEngine]; return; }
    if (permission != AVAuthorizationStatusNotDetermined) {
        [self fail:@"Доступ к микрофону запрещён. Разрешите его для приложения в настройках конфиденциальности macOS или введите текст вручную."]; return;
    }
    [AVCaptureDevice requestAccessForMediaType:AVMediaTypeAudio completionHandler:^(BOOL granted) {
        dispatch_async(self.queue, ^{ @autoreleasepool {
            if (![self isPending]) return;
            if (granted) [self startEngine];
            else [self fail:@"Доступ к микрофону не разрешён. Можно ввести текст вручную."];
        }});
    }];
}
- (void)startEngine {
    if (![self isPending]) return;
    @try {
        _engine = [AVAudioEngine new];
        AVAudioInputNode *input = _engine.inputNode;
        AVAudioFormat *format = [input outputFormatForBus:0];
        if (!format || !isfinite(format.sampleRate) || format.sampleRate <= 0 || format.sampleRate > 192000 || !format.channelCount ||
            format.commonFormat != AVAudioPCMFormatFloat32 || _maximum * format.sampleRate > UINT32_MAX) {
            [self fail:@"Микрофон недоступен или его формат не поддерживается. Проверьте устройство либо введите текст вручную."]; return;
        }
        _rate = format.sampleRate;
        [input installTapOnBus:0 bufferSize:2048 format:format block:^(AVAudioPCMBuffer *buffer, AVAudioTime *when) {
            [self consumeBuffer:buffer];
        }];
        [_lock lock];
        if (_state == Cancelled) { [_lock unlock]; [self stopEngine]; return; }
        [_lock unlock];
        NSError *error = nil;
        if (![_engine startAndReturnError:&error]) {
            [self fail:@"Не удалось начать запись. Проверьте микрофон и разрешение macOS или введите текст вручную."]; return;
        }
        [_lock lock];
        if (_state == Cancelled) { [_lock unlock]; [self stopEngine]; return; }
        _started = NSProcessInfo.processInfo.systemUptime;
        [self armLimit];
        _state = Recording;
        [_lock unlock];
    } @catch (NSException *exception) {
        [self fail:@"Не удалось открыть микрофон. Проверьте устройство или введите текст вручную."];
    }
}
- (void)armLimit {
    _timer = dispatch_source_create(DISPATCH_SOURCE_TYPE_TIMER, 0, 0, _queue);
    dispatch_source_set_timer(_timer, dispatch_time(DISPATCH_TIME_NOW, (int64_t)(_maximum * NSEC_PER_SEC)), DISPATCH_TIME_FOREVER, 10 * NSEC_PER_MSEC);
    __weak NrtkCapture *weak = self;
    dispatch_source_set_event_handler(_timer, ^{ @autoreleasepool {
        NrtkCapture *capture = weak;
        if (!capture) return;
        [capture.lock lock];
        BOOL finish = capture.state == Recording;
        if (finish) { capture.limited = YES; capture.state = Processing; capture.elapsed = capture.maximum; }
        [capture.lock unlock];
        if (finish) [capture finish];
    }});
    dispatch_resume(_timer);
}
- (void)consumeBuffer:(AVAudioPCMBuffer *)buffer {
    [_lock lock];
    if (_state != Recording) { [_lock unlock]; return; }
    if (!buffer.floatChannelData || buffer.format.sampleRate != _rate || !buffer.format.channelCount) {
        _state = Failed; _message = @"Формат микрофона изменился во время записи. Повторите запись или введите текст вручную.";
        Erase(_audio); [_lock unlock]; dispatch_async(_queue, ^{ [self stopEngine]; }); return;
    }
    NSUInteger existing = _audio.length / sizeof(float), maximum = (NSUInteger)(_maximum * _rate);
    NSUInteger count = MIN((NSUInteger)buffer.frameLength, maximum - MIN(maximum, existing));
    NSUInteger start = _audio.length;
    [_audio increaseLengthBy:count * sizeof(float)];
    float *out = (float *)((uint8_t *)_audio.mutableBytes + start);
    AVAudioChannelCount channels = buffer.format.channelCount;
    BOOL interleaved = buffer.format.interleaved;
    for (NSUInteger i = 0; i < count; i++) {
        double value = 0;
        for (AVAudioChannelCount channel = 0; channel < channels; channel++)
            value += interleaved ? buffer.floatChannelData[0][i * channels + channel] : buffer.floatChannelData[channel][i];
        out[i] = (float)fmax(-1, fmin(1, value / channels));
    }
    _elapsed = (existing + count) / _rate;
    if (existing + count >= maximum) {
        _limited = YES; _state = Processing;
        dispatch_async(_queue, ^{ @autoreleasepool { [self finish]; } });
    }
    [_lock unlock];
}
- (void)stopEngine {
    if (_timer) { dispatch_source_cancel(_timer); _timer = nil; }
    if (_engine) {
        @try { [_engine stop]; [_engine.inputNode removeTapOnBus:0]; } @catch (NSException *exception) { }
        _engine = nil;
    }
}
- (void)finish {
    [_lock lock];
    NSInteger state = _state;
    if (state == Ready || state == Cancelled || state == Failed) { [_lock unlock]; [self stopEngine]; return; }
    if (state == Pending) { [_lock unlock]; [self fail:@"Запись ещё не началась. Дождитесь разрешения микрофона."]; return; }
    if (_started) _elapsed = fmin(_maximum, NSProcessInfo.processInfo.systemUptime - _started);
    _state = Processing;
    [_lock unlock];
    [self stopEngine];
    [_lock lock]; NSMutableData *raw = [_audio mutableCopy]; Erase(_audio); [_lock unlock];
    @try {
        NSError *error = nil;
        NSMutableData *converted = Convert(raw, _rate, &error);
        Erase(raw);
        if (!converted) { [self fail:@"Не удалось обработать звук микрофона. Повторите запись или введите текст вручную."]; return; }
        [_lock lock];
        if (_state == Cancelled) Erase(converted);
        else { _audio = converted; _state = Ready; }
        [_lock unlock];
    } @catch (NSException *exception) { Erase(raw); [self fail:@"Не удалось обработать запись. Можно ввести текст вручную."]; }
}
- (void)cancel {
    [_lock lock]; _state = Cancelled; [_lock unlock];
    dispatch_async(_queue, ^{ [self stopEngine]; [self.lock lock]; Erase(self.audio); [self.lock unlock]; });
}
@end

void *nrtk_capture_new(void) { @autoreleasepool { return (__bridge_retained void *)[NrtkCapture new]; } }
void nrtk_capture_start(void *handle) {
    NrtkCapture *capture = (__bridge NrtkCapture *)handle;
    dispatch_async(capture.queue, ^{ @autoreleasepool { [capture authorize]; } });
}
void nrtk_capture_finish(void *handle) {
    NrtkCapture *capture = (__bridge NrtkCapture *)handle;
    dispatch_async(capture.queue, ^{ @autoreleasepool { [capture finish]; } });
}
int nrtk_capture_status(void *handle) {
    NrtkCapture *capture = (__bridge NrtkCapture *)handle;
    [capture.lock lock]; int state = (int)capture.state; [capture.lock unlock]; return state;
}
double nrtk_capture_elapsed(void *handle) {
    NrtkCapture *capture = (__bridge NrtkCapture *)handle;
    [capture.lock lock];
    double value = capture.state == Recording && capture.started ? fmin(capture.maximum, NSProcessInfo.processInfo.systemUptime - capture.started) : capture.elapsed;
    [capture.lock unlock]; return value;
}
int nrtk_capture_limited(void *handle) {
    NrtkCapture *capture = (__bridge NrtkCapture *)handle;
    [capture.lock lock]; BOOL value = capture.limited; [capture.lock unlock]; return value;
}
size_t nrtk_capture_copy(void *handle, float *output, size_t capacity) {
    NrtkCapture *capture = (__bridge NrtkCapture *)handle;
    [capture.lock lock];
    size_t count = capture.state == Ready ? capture.audio.length / sizeof(float) : 0;
    if (count && output && capacity >= count) memcpy(output, capture.audio.bytes, count * sizeof(float));
    [capture.lock unlock]; return count;
}
void nrtk_capture_error(void *handle, char *output, size_t capacity) {
    NrtkCapture *capture = (__bridge NrtkCapture *)handle;
    [capture.lock lock];
    if (capacity) { strlcpy(output, capture.message.UTF8String ?: "", capacity); }
    [capture.lock unlock];
}
void nrtk_capture_cancel(void *handle) { [(__bridge NrtkCapture *)handle cancel]; }
void nrtk_capture_free(void *handle) {
    if (!handle) return;
    NrtkCapture *capture = CFBridgingRelease(handle);
    [capture cancel]; // Queue/completion blocks retain the object until cancellation is observed.
}
