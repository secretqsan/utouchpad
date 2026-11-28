package radial

import (
	"context"
	"errors"
	"sync"

	"github.com/Alia5/VIIPER/device"
	"github.com/Alia5/VIIPER/usb"
	"github.com/Alia5/VIIPER/usbip"
)

// Radial is a Windows radial controller HID device.
type Radial struct {
	// notify wakes a waiting interrupt transfer when a state is queued.
	notify chan struct{}
	// queueMu guards pending. Dial deltas are relative, so queued frames
	// accumulate instead of replacing each other.
	queueMu    sync.Mutex
	pending    []InputState
	descriptor usb.Descriptor

	stateMu sync.Mutex
	// lastState re-emits button state on poll timeouts without repeating a dial
	// delta that was already consumed.
	lastState InputState
}

// New returns a new radial controller device.
func New(o *device.CreateOptions) (*Radial, error) {
	r := &Radial{
		descriptor: MakeDescriptor(),
	}
	if o != nil {
		if o.IDVendor != nil {
			r.descriptor.Device.IDVendor = *o.IDVendor
		}
		if o.IDProduct != nil {
			r.descriptor.Device.IDProduct = *o.IDProduct
		}
	}
	r.notify = make(chan struct{}, 1)
	return r, nil
}

// UpdateInputState pushes a new state. It never blocks.
//
// Dial deltas merge only while the button state is unchanged and their sum fits
// one report. Button edges and excess rotation remain separate queued reports.
func (r *Radial) UpdateInputState(state InputState) {
	r.queueMu.Lock()
	merged := false
	if n := len(r.pending); n > 0 {
		last := &r.pending[n-1]
		combined := int(last.Dial) + int(state.Dial)
		if last.Buttons == state.Buttons && combined >= int(DialMin) && combined <= int(DialMax) {
			last.Dial = int16(combined)
			merged = true
		}
	}
	if !merged {
		r.pending = append(r.pending, state)
	}
	r.queueMu.Unlock()

	select {
	case r.notify <- struct{}{}:
	default:
	}
}

// popPending removes and returns the oldest undelivered state.
func (r *Radial) popPending() (InputState, bool) {
	r.queueMu.Lock()
	defer r.queueMu.Unlock()

	if len(r.pending) == 0 {
		return InputState{}, false
	}

	state := r.pending[0]
	copy(r.pending, r.pending[1:])
	r.pending = r.pending[:len(r.pending)-1]
	return state, true
}

// HandleTransfer implements interrupt IN transfers. A poll timeout yields a
// neutral frame that keeps only the button state: repeating the last dial delta
// would make Windows accumulate rotation the user never performed.
func (r *Radial) HandleTransfer(ctx context.Context, ep uint32, dir uint32, out []byte) []byte {
	if dir != usbip.DirIn || ep != 1 {
		return nil
	}

	for {
		if st, ok := r.popPending(); ok {
			r.stateMu.Lock()
			r.lastState = st
			r.stateMu.Unlock()
			return st.BuildReport()
		}

		select {
		case <-ctx.Done():
			if errors.Is(ctx.Err(), context.DeadlineExceeded) {
				r.stateMu.Lock()
				st := InputState{Buttons: r.lastState.Buttons}
				r.stateMu.Unlock()
				return st.BuildReport()
			}
			return nil
		case <-r.notify:
		}
	}
}

// GetDescriptor returns the device's USB descriptor.
func (r *Radial) GetDescriptor() *usb.Descriptor {
	return &r.descriptor
}

// GetDeviceSpecificArgs returns no radial-specific creation arguments.
func (r *Radial) GetDeviceSpecificArgs() map[string]any {
	return map[string]any{}
}
