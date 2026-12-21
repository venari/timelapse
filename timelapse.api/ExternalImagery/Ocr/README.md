# OCR model for reading timestamps burnt into feed images

Used by `OverlayTextReader` (see `OverlayTime.cs`) when a feed's "Photo time" is "Read from the text in the image".

| File | What | Source | SHA-256 |
|---|---|---|---|
| `ch_PP-OCRv4_rec_infer.onnx` | PaddleOCR PP-OCRv4 text-line recognition model, converted to ONNX | https://huggingface.co/SWHL/RapidOCR/blob/main/PP-OCRv4/ch_PP-OCRv4_rec_infer.onnx (RapidOCR's conversion of the official PaddleOCR model) | `48fc40f24f6d2a207a2b1091d3437eb3cc3eb6b676dc3ef9c37384005483683b` |
| `ppocr_keys_v1.txt` | Its character list (class 0 is the CTC blank; a space follows the last line) | https://github.com/PaddlePaddle/PaddleOCR/blob/release/2.7/ppocr/utils/ppocr_keys_v1.txt | |

Both are Apache License 2.0 (PaddleOCR, RapidOCR).

Why this model: recognition only (no text detection), since each feed says where its timestamp is. Despite the name it reads Latin letters, digits and punctuation, and it read small (8 px) overlay text better than PaddleOCR's English-only v3 model in testing (2026-12-21). Only ASCII outputs are used.
