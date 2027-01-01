#pragma once

// Declarations for the three FlyPin recorder helpers on 64-bit macOS.
// The native Apple build uses the system headers, never this file.
#include <math.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>
#include <unistd.h>
#import <objc/NSObject.h>
#import <dispatch/dispatch.h>

// Let the target headers select BOOL, the NS integer types and dispatch ARC ownership.
#ifndef MIN
#define MIN(a, b) ((a) < (b) ? (a) : (b))
#endif

typedef double CGFloat;
typedef struct _NSRange { NSUInteger location, length; } NSRange;
#define NSMakeRange(start, count) ((NSRange){ (start), (count) })

typedef struct {
    unsigned long state;
    id __unsafe_unretained *itemsPtr;
    unsigned long *mutationsPtr;
    unsigned long extra[5];
} NSFastEnumerationState;

@protocol NSFastEnumeration
- (NSUInteger)countByEnumeratingWithState:(NSFastEnumerationState *)state
                                 objects:(id __unsafe_unretained *)items
                                   count:(NSUInteger)capacity;
@end

@interface NSArray<__covariant Element> : NSObject <NSFastEnumeration>
+ (instancetype)array;
+ (instancetype)arrayWithObjects:(id const __unsafe_unretained *)objects count:(NSUInteger)count;
@property(readonly) NSUInteger count;
@property(readonly) Element firstObject;
@end

@interface NSMutableArray<Element> : NSArray<Element>
- (void)addObject:(Element)object;
- (void)removeObjectAtIndex:(NSUInteger)index;
@end

@interface NSDictionary<Key, Value> : NSObject
+ (instancetype)dictionary;
+ (instancetype)dictionaryWithObjects:(id const __unsafe_unretained *)objects
                              forKeys:(id const __unsafe_unretained *)keys
                                count:(NSUInteger)count;
- (Value)objectForKey:(Key)key;
- (Value)objectForKeyedSubscript:(Key)key;
@end

@interface NSMutableDictionary<Key, Value> : NSDictionary<Key, Value>
- (void)setObject:(Value)value forKeyedSubscript:(Key)key;
@end

@interface NSNumber : NSObject
+ (NSNumber *)numberWithBool:(BOOL)value;
+ (NSNumber *)numberWithInt:(int)value;
+ (NSNumber *)numberWithUnsignedInt:(unsigned int)value;
+ (NSNumber *)numberWithLongLong:(long long)value;
@property(readonly) long long longLongValue;
@property(readonly) NSInteger integerValue;
@end

@class NSData;
enum { NSUTF8StringEncoding = 4 };
@interface NSString : NSObject
+ (instancetype)stringWithUTF8String:(const char *)text;
- (NSString *)stringByAppendingString:(NSString *)suffix;
- (NSData *)dataUsingEncoding:(NSUInteger)encoding;
- (BOOL)isEqualToString:(NSString *)other;
@property(readonly) NSUInteger length;
@property(readonly) const char *UTF8String;
@end

@interface NSData : NSObject
+ (instancetype)data;
- (NSString *)base64EncodedStringWithOptions:(NSUInteger)options;
@property(readonly) const void *bytes;
@property(readonly) NSUInteger length;
@end

@interface NSMutableData : NSData
+ (instancetype)dataWithLength:(NSUInteger)length;
- (void)increaseLengthBy:(NSUInteger)amount;
- (void)replaceBytesInRange:(NSRange)range withBytes:(const void *)bytes length:(NSUInteger)length;
@property(readonly) void *mutableBytes;
@end

@interface NSError : NSObject
@property(readonly) NSString *localizedDescription;
@end

@interface NSJSONSerialization : NSObject
+ (NSData *)dataWithJSONObject:(id)object options:(NSUInteger)options error:(NSError **)error;
@end

@interface NSProcessInfo : NSObject
+ (NSProcessInfo *)processInfo;
@property(readonly) NSDictionary<NSString *, NSString *> *environment;
@end

@interface NSDate : NSObject
+ (instancetype)dateWithTimeIntervalSinceNow:(double)interval;
@end

@interface NSRunLoop : NSObject
+ (NSRunLoop *)currentRunLoop;
- (void)runUntilDate:(NSDate *)date;
- (void)run;
@end
