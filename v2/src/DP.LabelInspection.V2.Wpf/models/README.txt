把飞桨 PP-OCR 识别模型放在这个目录：
  rec.onnx   识别模型
  dict.txt   字典
  det.onnx   检测模型（可选）
也可以用环境变量 DP_LABEL_REC_MODEL / DP_LABEL_REC_DICT / DP_LABEL_DET_MODEL 指定，或在“设置”页手动加载。
模型文件不进源码仓库。
