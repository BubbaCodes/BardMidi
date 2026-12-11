from dataclasses import asdict, dataclass


@dataclass(frozen=True)
class Instrument:
    id: str
    name: str
    family: str
    gm_program: int

    def to_dict(self) -> dict:
        return asdict(self)


# Programs are zero-based General MIDI preview approximations, not game action IDs.
INSTRUMENTS = (
    Instrument("harp", "Harp", "strings", 46),
    Instrument("lute", "Lute", "strings", 24),
    Instrument("fiddle", "Fiddle", "strings", 110),
    Instrument("violin", "Violin", "strings", 40),
    Instrument("viola", "Viola", "strings", 41),
    Instrument("cello", "Cello", "strings", 42),
    Instrument("double-bass", "Double Bass", "strings", 43),
    Instrument("electric-guitar-overdriven", "Electric Guitar: Overdriven", "strings", 29),
    Instrument("electric-guitar-clean", "Electric Guitar: Clean", "strings", 27),
    Instrument("electric-guitar-muted", "Electric Guitar: Muted", "strings", 28),
    Instrument("electric-guitar-power-chords", "Electric Guitar: Power Chords", "strings", 30),
    Instrument("electric-guitar-special", "Electric Guitar: Special", "strings", 31),
    Instrument("flute", "Flute", "woodwind", 73),
    Instrument("oboe", "Oboe", "woodwind", 68),
    Instrument("clarinet", "Clarinet", "woodwind", 71),
    Instrument("fife", "Fife", "woodwind", 72),
    Instrument("panpipes", "Panpipes", "woodwind", 75),
    Instrument("saxophone", "Saxophone", "woodwind", 65),
    Instrument("trumpet", "Trumpet", "brass", 56),
    Instrument("trombone", "Trombone", "brass", 57),
    Instrument("tuba", "Tuba", "brass", 58),
    Instrument("horn", "Horn", "brass", 60),
    Instrument("piano", "Piano", "keyboard", 0),
    Instrument("timpani", "Timpani", "percussion", 47),
    Instrument("bongo", "Bongo", "percussion", 115),
    Instrument("bass-drum", "Bass Drum", "percussion", 116),
    Instrument("snare-drum", "Snare Drum", "percussion", 118),
    Instrument("cymbal", "Cymbal", "percussion", 119),
)


def get_instrument(instrument_id: str) -> Instrument:
    for instrument in INSTRUMENTS:
        if instrument.id == instrument_id:
            return instrument
    raise ValueError(f"Unknown instrument '{instrument_id}'. Use 'bardmidi instruments'.")
